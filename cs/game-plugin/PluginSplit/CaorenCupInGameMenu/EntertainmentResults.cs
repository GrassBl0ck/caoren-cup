using System.Globalization;
using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Timers;

namespace CaorenCup.Features.InGameMenu;

public sealed partial class CaorenCupInGameMenuPlugin
{
    private readonly CustomHudMenuSurface _resultsHud = new("panorama/layout/custom_game/caoren_results.xml");
    private readonly ResultsWindow _resultsWindow = new();
    private readonly Dictionary<uint, ResultView> _resultViews = [];
    private readonly Dictionary<int, string> _resultMvps = [];
    private Guid _resultMatch;
    private ResultsPresentation? _resultPage;
    private MatchReview? _finishedReview;
    private int _lastResultRound, _nativeRound;
    private float? _resultEnd;
    private float _resultDelay;
    private bool _replayReady;
    private long _resultErrorAt;

    private sealed class ResultView
    {
        internal readonly HudPaint Paint = new();
        internal WalletPulse Pulse = new();
        internal ResultBrowser Browser = new();
        internal bool Held, Capture, Dismissed, Visible;
        internal int Rows;
        internal bool NeedsPaint = true;
    }

    private static IEntertainmentSource? ResultSource()
    {
        if (CaorenCupRandomAccess.TryGet() is IEntertainmentSource random && random.Results.Match != Guid.Empty) return random;
        if (CaorenCupGameModeRegistry.Find("chaos") is IEntertainmentSource chaos && chaos.Results.Match != Guid.Empty) return chaos;
        return null;
    }

    private static float MatchSetting(string name, float fallback)
    {
        var raw = ManagedCvarScope.ReadCurrentValue(name);
        if (bool.TryParse(raw, out bool flag)) return flag ? 1 : 0;
        return float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) &&
            float.IsFinite(value) ? value : fallback;
    }

    private void RegisterResults()
    {
        AddCommand("css_results", "查看本场结算", (player, _) =>
        {
            if (player == null || !IsHuman(player) || OtherMenuOwnsInput(player)) return;
            if (_resultViews.TryGetValue(player.EntityHandle.Raw, out var view) && view.Capture)
            {
                HideResults(player, view);
                return;
            }
            if (!_replayReady && !_resultsWindow.Final || !InspectResults(player, true)) Chat(player.SteamID.ToString(), "回合结束后按住 HUD 查看本轮；整场结束后可查看本场结算。");
        });
        RegisterEventHandler<EventRoundStart>((_, _) =>
        {
            var rules = Utilities.GetGameRules();
            if (rules is { WarmupPeriod: false })
            {
                _nativeRound = rules.TotalRoundsPlayed + 1;
                _finishedReview = null;
                _replayReady = false;
                ResetResults(false);
                if (ResultSource() is { } source)
                {
                    SyncMatch(source.Results);
                    _lastResultRound = source.Results.Review?.Latest.Report.Number ?? 0;
                }
            }
            return HookResult.Continue;
        }, HookMode.Pre);
        RegisterEventHandler<EventRoundMvp>((e, _) =>
        {
            if (_nativeRound > 0 && ResultSource() is { } source &&
                e.Userid is { IsValid: true, IsBot: false, IsHLTV: false, SteamID: not 0 } player)
            {
                SyncMatch(source.Results);
                _resultMvps[_nativeRound] = player.SteamID.ToString();
            }
            return HookResult.Continue;
        });
        RegisterEventHandler<EventRoundEnd>((e, _) =>
        {
            if (ResultSource() is not { } source || Utilities.GetGameRules() is not { WarmupPeriod: false } ||
                e.Reason == (int)CounterStrikeSharp.API.Modules.Entities.Constants.RoundEndReason.GameCommencing)
                return HookResult.Continue;
            SyncMatch(source.Results);
            if (_resultEnd == null && !_resultsWindow.Native)
            {
                _resultEnd = Server.CurrentTime;
                _resultDelay = Math.Clamp(MatchSetting("mp_round_restart_delay", 7), 0, 60);
            }
            return HookResult.Continue;
        }, HookMode.Pre);
        RegisterEventHandler<EventCsWinPanelMatch>((_, _) =>
        {
            // Precedes mode cleanup, including when the native panel arrives before the first paint.
            var review = ResultSource()?.Results.Review ?? _resultsWindow.Review;
            if (review != null && review.Match == _resultMatch)
            {
                _finishedReview = review;
                _resultPage = new(review, _resultMvps.Values);
            }
            _resultsWindow.NativeOpening();
            _resultEnd = null;
            _replayReady = false;
            RemoveResults();
            return HookResult.Continue;
        }, HookMode.Pre);
        RegisterListener<Listeners.OnMapEnd>(() => ResetResults(true));
        AddTimer(.1f, TickResults, TimerFlags.REPEAT);
    }

    private void SyncMatch(MatchBook book)
    {
        if (_resultMatch == book.Match) return;
        ResetResults(true);
        _resultMatch = book.Match;
    }

    private void ResetResults(bool clearMatch)
    {
        RemoveResults();
        _resultEnd = null;
        _resultsWindow.StartRound();
        if (_finishedReview == null) _resultPage = null;
        if (!clearMatch) return;
        _resultPage = null;
        _finishedReview = null;
        _replayReady = false;
        _resultMvps.Clear();
        _resultMatch = Guid.Empty;
        _lastResultRound = 0;
    }

    private void RemoveResults()
    {
        _resultViews.Clear();
        _resultsHud.RemoveEntity();
    }

    private void TickResults()
    {
        if (!_enabled) return;
        try
        {
            var source = ResultSource();
            if (source == null && _resultMatch == Guid.Empty && _finishedReview == null) return;
            if (source != null) SyncMatch(source.Results);
            var rules = Utilities.GetGameRules();
            if (rules is { GamePhase: 5 })
            {
                if (_resultsHud.IsAlive) RemoveResults();
                _replayReady = false;
                return;
            }
            if (_finishedReview != null && rules is { WarmupPeriod: true, GameRestart: false })
                _replayReady = true;
            if (source == null && _finishedReview == null)
            {
                ResetResults(true);
                return;
            }
            var now = Server.CurrentTime;
            if (_resultEnd is { } end && _resultsWindow.Review == null &&
                source?.Results.Review is { } review && review.Latest.Report.Number > _lastResultRound)
            {
                bool final = ResultsWindow.IsFinal(review, _nativeRound, (int)MatchSetting("mp_maxrounds", 0),
                    (int)MatchSetting("mp_winlimit", 0), MatchSetting("mp_match_can_clinch", 1) > 0,
                    MatchSetting("mp_overtime_enable", 0) > 0);
                _lastResultRound = review.Latest.Report.Number;
                _resultsWindow.Show(review, final, end, _resultDelay);
                _resultPage = new(review, _resultMvps.Values);
            }
            bool showing = _resultsWindow.Visible(now);
            if (!showing && !_resultsHud.IsAlive && (_resultEnd != null || source == null)) return;
            foreach (var player in Utilities.GetPlayers().Where(IsHuman))
            {
                var raw = player.EntityHandle.Raw;
                _resultViews.TryGetValue(raw, out var view);
                bool blocked = OtherMenuOwnsInput(player);
                if (!blocked && (showing || _replayReady && view?.Capture == true))
                {
                    if (view?.Dismissed != true) PaintResults(player);
                    continue;
                }
                if (view?.Visible == true) HideResults(player, view);
                var wallet = !blocked && _resultEnd == null && !_resultsWindow.Native && player.TeamNum is 2 or 3
                    ? source?.Wallet(player.SteamID.ToString()) : null;
                if (wallet != null) PaintWallet(player, wallet.Value, now);
                else view?.Paint.Style(_resultsHud, player, "wallet", "on", "");
            }
        }
        catch (Exception error)
        {
            RemoveResults();
            if (Environment.TickCount64 < _resultErrorAt) return;
            _resultErrorAt = Environment.TickCount64 + 30000;
            Console.Error.WriteLine($"[草台杯] 结算显示失败：{error.Message}");
        }
    }

    private ResultView? EnsureResults(CCSPlayerController player)
    {
        if (!_resultsHud.IsAlive)
        {
            _resultViews.Clear();
            _resultsHud.EnsureEntity();
            if (!_resultsHud.IsAlive) return null;
        }
        uint raw = player.EntityHandle.Raw;
        if (!_resultViews.TryGetValue(raw, out var view)) _resultViews[raw] = view = new();
        return view;
    }

    private void PaintWallet(CCSPlayerController player, TicketBalance wallet, float now)
    {
        if (EnsureResults(player) is not { } view) return;
        var paint = view.Paint;
        string change = view.Pulse.Update(wallet, now);
        paint.Style(_resultsHud, player, "wallet", "on", "On");
        paint.Text(_resultsHud, player, "balance", wallet.Balance.ToString());
        paint.Text(_resultsHud, player, "delta", change);
        paint.Style(_resultsHud, player, "wallet", "pulse", change == "" ? "" :
            view.Pulse.Revision % 2 == 0 ? "GainA" : "GainB");
        int bars = wallet.Limit == 0 ? 0 : Math.Clamp(wallet.Performance * 4 / wallet.Limit, 0, 4);
        paint.Style(_resultsHud, player, "meter", "count", "Lit" + bars);
    }

    private bool InspectResults(CCSPlayerController player, bool held)
    {
        uint raw = player.EntityHandle.Raw;
        if (!held)
        {
            if (!_resultViews.TryGetValue(raw, out var existing) || !existing.Held) return false;
            existing.Held = false;
            if (existing.Capture) _resultsHud.ReleaseInput(player);
            existing.Capture = false;
            existing.Paint.Style(_resultsHud, player, "roundStats", "held", "");
            if (_replayReady) HideResults(player, existing);
            return true;
        }
        if (!_enabled || _resultPage == null || (!_resultsWindow.Visible(Server.CurrentTime) && !_replayReady) ||
            OtherMenuOwnsInput(player) || Utilities.GetGameRules() is not { GamePhase: not 5 } ||
            EnsureResults(player) is not { } view) return false;
        view.Dismissed = false;
        view.Held = true;
        PaintResults(player);
        if (_resultsWindow.Final || _replayReady)
        {
            _resultsHud.SetInputCapture(player, true);
            view.Capture = true;
        }
        else view.Paint.Style(_resultsHud, player, "roundStats", "held", "On");
        return true;
    }

    private void HideResults(CCSPlayerController player, ResultView view)
    {
        if (view.Capture) _resultsHud.ReleaseInput(player);
        view.Held = view.Capture = view.Visible = false;
        view.NeedsPaint = true;
        view.Paint.Style(_resultsHud, player, "roundStats", "held", "");
        view.Paint.Style(_resultsHud, player, "report", "stage", "");
    }

    private bool ResultClick(CCSPlayerController player, CCSCustomHudLayout layout, string id)
    {
        if (!_resultsHud.IsOurLayout(layout)) return false;
        if (_resultPage == null || !_resultViews.TryGetValue(player.EntityHandle.Raw, out var view) ||
            !view.Capture || OtherMenuOwnsInput(player) || (!_resultsWindow.Visible(Server.CurrentTime) && !_replayReady)) return true;
        if (id == "dismiss")
        {
            HideResults(player, view);
            view.Dismissed = true;
            return true;
        }
        view.Browser.Navigate(id, _resultPage.Match.Mode == "random", _resultPage.Players.Length, view.Rows);
        view.NeedsPaint = true;
        PaintResults(player);
        return true;
    }

    private void PaintResults(CCSPlayerController player)
    {
        if (_resultPage is not { } result || EnsureResults(player) is not { } view || !view.NeedsPaint) return;
        var id = player.SteamID.ToString();
        var paint = view.Paint;
        var latest = result.Match.Latest.Report;
        void Text(string field, string value) => paint.Text(_resultsHud, player, field, value);
        void Style(string panel, string group, string value) => paint.Style(_resultsHud, player, panel, group, value);
        if (!view.Visible) view.Browser.Focus(id, result.Players);
        view.Visible = true;
        view.NeedsPaint = false;
        Style("wallet", "on", "");
        if (!_resultsWindow.Final && !_replayReady)
        {
            var tickets = latest.Players.FirstOrDefault(p => p.Id == id)?.Tickets;
            Text("objective", tickets == null ? latest.Objective : ResultsPresentation.Balance(tickets, false));
            Text("income", tickets?.Income ?? result.Star(latest));
            Text("reminder", tickets?.Reminder ?? latest.Modifiers);
            Text("moment", result.Spotlight);
            Text("stats", result.PersonalRound(id));
            Style("report", "stage", "Round");
            return;
        }
        var page = result.Render(view.Browser, id);
        var offset = view.Browser.Page * ResultBrowser.Capacity;
        view.Rows = page.Rows.Count;
        Text("heading", page.Heading);
        Text("scores", result.Score + "    " + result.Winner);
        Text("summaryText", page.Summary);
        Text("page", $"{view.Browser.Page + 1} / {Math.Max(1, (view.Rows + ResultBrowser.Capacity - 1) / ResultBrowser.Capacity)}");
        Text("extra", page.Rows.ElementAtOrDefault(view.Browser.Selected)?.Body ??
            (view.Rows == 0 ? "本场没有符合条件的记录" : "按住查看 HUD 可翻页和选择详情"));
        Style("board", "mode", result.Match.Mode == "random" ? "Random" : "Chaos");
        Style("board", "tab", "Tab" + view.Browser.Tab);
        for (int i = 0; i < ResultBrowser.Capacity; i++)
        {
            var row = page.Rows.ElementAtOrDefault(offset + i);
            Style("row" + i, "show", row == null ? "" : "On");
            if (row == null) continue;
            bool card = row.Icon.StartsWith("Icon_", StringComparison.Ordinal);
            Style("glyph" + i, "icon", row.Icon);
            Style("glyph" + i, "tint", card ? row.Tone : "");
            Style("motion" + i, "icon", card ? "" : row.Icon);
            Style("row" + i, "tone", card ? "" : row.Tone);
            Style("row" + i, "selected", offset + i == view.Browser.Selected ? "Selected" : "");
            Text("name" + i, row.Name);
            Text("value" + i, row.Value);
        }
        Style("report", "stage", "Final");
    }
}
