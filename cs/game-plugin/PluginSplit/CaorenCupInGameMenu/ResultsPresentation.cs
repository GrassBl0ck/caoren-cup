using CaorenCup.Contracts;

namespace CaorenCup.Features.InGameMenu;

// The native win panel has no reliable per-client "closed" acknowledgement.
// Use only the existing round intermission and relinquish it on the first native signal.
internal sealed class ResultsWindow
{
    public MatchReview? Review { get; private set; }
    public bool Final { get; private set; }
    public bool Native { get; private set; }
    public float Opens { get; private set; }
    public float Ends { get; private set; }
    public bool Visible(float now) => !Native && Review != null && now >= Opens && now < Ends;

    public static bool IsFinal(MatchReview result, int played, int maxRounds, int winLimit, bool clinch, bool overtime)
    {
        if (result.Mode == "random") return result.Latest.Report.Number >= 24;
        int leader = Math.Max(result.TeamA, result.TeamB);
        if (winLimit > 0 && leader >= winLimit) return true;
        if (maxRounds <= 0) return false;
        if (clinch && played <= maxRounds && leader > maxRounds / 2) return true;
        return played == maxRounds && (!overtime || result.TeamA != result.TeamB);
    }

    public void StartRound()
    {
        Review = null;
        Final = Native = false;
        Opens = Ends = 0;
    }

    public void Show(MatchReview review, bool final, float roundEnd, float delay)
    {
        if (Native || Review != null) return;
        Review = review;
        Final = final;
        Opens = roundEnd + Math.Min(.8f, delay * .14f);
        Ends = roundEnd + Math.Max(0, delay - .15f);
    }

    public void NativeOpening()
    {
        Native = true;
        Ends = 0;
    }
}

internal sealed class WalletPulse
{
    private TicketBalance? _last;
    private int _earned;
    private float _until;
    private bool _cap;
    public int Revision { get; private set; }
    public string Update(TicketBalance next, float now)
    {
        if (_last is not { } prior || prior.Round != next.Round)
        {
            _earned = 0;
            _until = 0;
            _cap = false;
        }
        else if (next.Performance > prior.Performance)
        {
            _earned = (now >= _until ? 0 : _earned) + next.Performance - prior.Performance;
            _until = now + .6f;
            _cap = next.Limit > 0 && prior.Performance < next.Limit && next.Performance >= next.Limit;
            Revision++;
        }
        _last = next;
        return now < _until ? $"+{_earned}" + (_cap ? "   表现奖励已满" : "") : "";
    }
}

internal sealed record ResultRow(string Name, string Value, string Icon = "", string Tone = "", string Body = "");
internal sealed record ResultPage(string Heading, string Summary, List<ResultRow> Rows);
internal enum ResultTab { Overview, Build, Rounds, Honors, Personal }

internal sealed class ResultBrowser
{
    internal const int Capacity = 6;
    internal ResultTab Tab { get; private set; }
    internal int Page { get; private set; }
    internal int Player { get; private set; }
    internal int Selected { get; private set; } = -1;
    public void Navigate(string action, bool random, int players, int rows)
    {
        switch (action)
        {
            case "summary": Tab = ResultTab.Overview; break;
            case "build" when random: Tab = ResultTab.Build; break;
            case "recap": Tab = ResultTab.Rounds; break;
            case "honors": Tab = ResultTab.Honors; break;
            case "personal": Tab = ResultTab.Personal; break;
            case "prev": case "next":
                Page = Math.Clamp(Page + (action == "next" ? 1 : -1), 0, Math.Max(0, (rows - 1) / Capacity));
                Selected = -1;
                return;
            case "previousPlayer": case "nextPlayer":
                if (Tab != ResultTab.Build || players == 0) return;
                Player = (Player + players + (action == "nextPlayer" ? 1 : -1)) % players;
                break;
            default:
                if (!action.StartsWith("row", StringComparison.Ordinal) ||
                    !int.TryParse(action.AsSpan(3), out int index) || index is < 0 or >= Capacity) return;
                int absolute = Page * Capacity + index;
                if (absolute < rows) Selected = Selected == absolute ? -1 : absolute;
                return;
        }
        Page = 0;
        Selected = -1;
    }

    internal void Focus(string id, IReadOnlyList<MatchLine> players)
    {
        for (int i = 0; i < players.Count; i++)
            if (players[i].Id == id) Player = i;
    }
}

internal sealed class ResultsPresentation
{
    public MatchReview Match { get; }
    public MatchLine[] Players { get; }
    private readonly Dictionary<string, string> _names;
    private readonly Dictionary<string, int> _mvps;

    public ResultsPresentation(MatchReview match, IEnumerable<string> mvps)
    {
        Match = match;
        Players = match.Rounds.SelectMany(r => r.Report.Players).GroupBy(p => p.Id)
            .Select(g => g.Last() with
            {
                Kills = g.Sum(p => p.Kills), Deaths = g.Sum(p => p.Deaths),
                Assists = g.Sum(p => p.Assists), Damage = g.Sum(p => p.Damage)
            }).OrderBy(p => p.Team).ThenByDescending(p => p.Kills).ThenByDescending(p => p.Damage).ToArray();
        _names = Players.ToDictionary(p => p.Id, p => p.Name);
        _mvps = mvps.GroupBy(id => id).ToDictionary(g => g.Key, g => g.Count());
    }

    internal string Name(string id) => _names.GetValueOrDefault(id, "");
    public string Score => $"A   {Match.TeamA}   :   {Match.TeamB}   B";
    public string Winner => Match.TeamA == Match.TeamB ? "平局" : Match.TeamA > Match.TeamB ? "A 队获胜" : "B 队获胜";
    private static string Stats(MatchLine p) => $"{p.Kills} 杀   {p.Deaths} 死   {p.Assists} 助   {p.Damage} 伤害";
    internal string Star(RoundReport round) => round.Star == "" ? "" : $"回合之星   {Name(round.Star)}   ·   {round.StarReason}";
    internal static string Balance(TicketSummary t, bool last)
    {
        var text = $"余额 {t.Balance}    表现 {t.Performance}/{t.Limit}";
        return last ? text : text + $"    下轮 +{t.BaseNext}    可用 {(long)t.Balance + t.BaseNext}";
    }

    internal string PersonalRound(string id)
    {
        var line = Match.Latest.Report.Players.FirstOrDefault(p => p.Id == id);
        return line == null ? "" : Join(Stats(line), line.Detail);
    }

    private static string Join(params string[] parts) => string.Join("   ·   ", parts.Where(x => x.Length != 0));
    private static string MomentText(Moment? m) => m == null ? "" : (m.Carnival ? "狂欢 · " : "") + m.Text;
    public string Spotlight => MomentText(Match.Latest.Featured);

    public ResultPage Render(ResultBrowser browser, string id)
    {
        var random = Match.Mode == "random";
        switch (browser.Tab)
        {
            case ResultTab.Build when random && Players.Length > 0:
                var subject = Players[browser.Player];
                static int Order(BuildCard c) => c.State switch
                {
                    "主动" => 1, "被动" => 2, "团队" => 3, _ => 4
                };
                var cards = subject.Cards.OrderByDescending(c => c.Core).ThenBy(Order)
                    .ThenByDescending(c => c.Quality).ThenByDescending(c => c.Level);
                return new("最终构筑   /   " + subject.Name, subject.Economy,
                    cards.Select(c => new ResultRow($"{(c.Core ? "★ " : "")}{c.Name}  Lv.{c.Level}",
                        Join(c.State, c.Contribution), "Icon_" + c.Key, "Glyph_" + c.Quality, c.Description)).ToList());
            case ResultTab.Rounds:
                return new("回合回顾", $"共 {Match.Rounds.Count} 回合   ·   选择回合查看详情",
                    Match.Rounds.Select(r => Recap(r, id)).Reverse().ToList());
            case ResultTab.Honors:
                return new("本场荣誉", $"公开 {Match.Public.Count} 席   ·   并列获奖计为同一席",
                    Match.Public.Select(seat => new ResultRow(seat.Title,
                        string.Join("、", seat.Winners.Select(o => Name(o.Actor))),
                        Tone: seat.Category == (random ? 6 : 4) ? "Rare" : "",
                        Body: string.Join("   ", seat.Winners.Select(o => Name(o.Actor) + " · " + o.Reason)))).ToList());
            case ResultTab.Personal:
                var mine = Match.Earned.Where(o => o.Actor == id).OrderByDescending(o => o.Category).ToArray();
                return new("我的荣誉", $"共 {mine.Length} 项   ·   包含未公开展示的荣誉",
                    mine.Select(o => new ResultRow(o.Title, o.Reason, Tone: o.Category == (random ? 6 : 4) ? "Rare" : "")).ToList());
            default:
                var count = Match.Rounds.Select(r => r.Report.GameId).Distinct().Count();
                var label = Match.Kind switch
                {
                    EntertainmentKind.Intervention => "管理员干预", EntertainmentKind.Custom => "自定义", _ => "标准"
                };
                var summary = $"{label}对局   ·   共 {Match.Rounds.Count} 回合" + (random ? "" : $"   ·   {count} 种玩法");
                return new(random ? "随机乱斗" : "规则轮盘", Join(summary, Spotlight),
                    Players.Select(p => new ResultRow((p.Team == 2 ? "A   " : "B   ") + p.Name,
                        Stats(p) + $"   MVP {_mvps.GetValueOrDefault(p.Id)}" +
                        (random ? "" : $"   回合之星 {Match.Rounds.Count(r => r.Report.Star == p.Id)}"),
                        Tone: p.Team == 2 ? "SideA" : "SideB", Body: random ? p.Economy : SplitScore(p.Id))).ToList());
        }
    }

    private string SplitScore(string id)
    {
        var entries = Match.Rounds.Select(r => r.Report).GroupBy(r => r.GameId switch
        {
            "F17" or "F23" or "F41" or "F42" => "积分",
            "F01" or "F09" or "F10" or "F12" or "F19" or "F27" or "F28" or "F32" or "F33" or "F36" => "击杀",
            "F07" => "冰封", _ => "爆破"
        });
        return Join(entries.Select(group =>
        {
            var lines = group.SelectMany(r => r.Players).Where(p => p.Id == id).ToArray();
            return $"{group.Key} {lines.Length} 轮 · {lines.Sum(p => p.Kills)} 杀 {lines.Sum(p => p.Assists)} 助";
        }).ToArray());
    }

    private ResultRow Recap(RoundReview entry, string id)
    {
        var round = entry.Report;
        var me = round.Players.FirstOrDefault(p => p.Id == id);
        var result = round.WinningTeam == 0 ? "平" : me == null ? (round.WinningTeam == 2 ? "A 胜" : "B 胜")
            : round.WinningTeam == me.Team ? "胜" : "负";
        var extra = string.Join("   ", round.Moments.Where(m => m.Hidden && m != entry.Featured).Select(MomentText));
        return new($"R{round.Number:00}   {round.Title}   {result}", Join(round.Objective, Star(round)),
            round.GameId == "random" ? "" : round.GameId, result == "胜" ? "Won" : result == "负" ? "Lost" : "",
            Join(round.Modifiers, me == null ? "" : Join(Stats(me), me.Detail), MomentText(entry.Featured), extra));
    }
}
