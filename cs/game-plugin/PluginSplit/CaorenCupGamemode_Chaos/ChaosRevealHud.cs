using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Extensions;

namespace CaorenCup.Gamemodes.Chaos;

// Only a live draw owns an entity. Prepare one card at a time while the layout is still hidden.
internal sealed class ChaosRevealHud : IRevealSurface
{
    private static readonly string[] Themes = ["Move", "Life", "Throw", "Shoot", "Gear", "Intel", "Other"];
    private CCSCustomHudLayout? _hud;
    private RevealDraw? _draw;
    private int _card;
    private float _nextCard;
    private readonly HashSet<(string Panel, string Class)> _enabled = [];
    private readonly Dictionary<string, string> _themes = [];
    private readonly HashSet<uint> _guideReaders = [];
    private float _nextAudienceUpdate;

    public bool Prepare(RevealDraw draw)
    {
        Remove();
        _hud = Utilities.CreateEntityByName<CCSCustomHudLayout>("custom_hud_layout");
        if (_hud == null) return false;
        _hud.StrLayout = "panorama/layout/custom_game/caoren_chaos_reveal.xml";
        _hud.DispatchSpawn();
        _draw = draw;
        if (draw.FullGame)
        {
            Class("chaos", "FullGame");
            Class("chaos", "Tier" + draw.Band);
            Class("chaos", "Swap", draw.Swap);
            Class("chaos", "Count" + (draw.Results.Length - 1));
            Class("motion", draw.Results[0].Id);
            _hud.SetDialogVariableString("dialog", "intensity", draw.Swap ? "交换大小身份 · 延续上一轮规则" :
                new[] { "原汁原味", "小有变化", "混乱升级", "大型狂欢", "彻底疯狂" }[draw.Band]);
            for (int i = 1; i < draw.Results.Length; i++)
            {
                var item = draw.Results[i];
                Class("extra" + i, "Present");
                Class("icon" + i, item.Id);
                _hud.SetDialogVariableString("dialog", "extra" + i, item.Title);
                _hud.SetDialogVariableString("dialog", "note" + i, item.Summary);
            }
        }
        _nextCard = Server.CurrentTime + .05f;
        return _hud.IsValid;
    }

    private static string Slot(int lane, int card) => $"slot{lane}_{card}";

    public bool AdvancePreparation(float now)
    {
        if (_hud is not { IsValid: true }) throw new InvalidOperationException("轮盘布局已被移除。");
        var strips = _draw!.Strips;
        int total = _draw.Swap ? 0 : strips.Length * RevealDraw.CardCount;
        if (_card == total) return true;
        if (now < _nextCard) return false;
        _nextCard = now + .025f;
        int lane = _card / RevealDraw.CardCount;
        int card = _card % RevealDraw.CardCount;
        Bind(Slot(lane, card), strips[lane][card], false);
        return ++_card == total;
    }

    public void Show(bool compact)
    {
        Class("chaos", "Combat", compact);
        RefreshAudience(Server.CurrentTime);
        Class("chaos", "Visible");
    }

    public void LoadBatch(int batch)
    {
        var cards = _draw!.Batch(batch);
        Class("chaos", "Spinning", false);
        Class("chaos", "Settled", false);
        Class("chaos", "Paired", cards.Length == 2);
        for (int lane = 0; lane < cards.Length; lane++)
        {
            Bind(Slot(lane, RevealDraw.Stop), cards[lane], false);
            Bind("result" + lane, cards[lane], true);
        }
    }

    public void Spin(bool fast)
    {
        Class("chaos", "Fast", fast);
        Class("chaos", "Spinning");
    }

    public void PinBatch() => Class("chaos", "Settled");
    public void Fold() => Class("chaos", "Fold");
    public void RefreshAudience(float now)
    {
        if (_hud is not { IsValid: true } hud || now < _nextAudienceUpdate) return;
        _nextAudienceUpdate = now + .1f;
        var guide = CaorenCupFirstRoundGuideAccess.TryGet();
        foreach (var player in HumanViewers())
        {
            var id = player.EntityHandle.Raw;
            var reading = HideFor(guide?.ViewFor(player.SteamID));
            if (reading ? _guideReaders.Add(id) : _guideReaders.Remove(id))
                hud.SetHasClassForPlayer(player, "chaos", "GuideReading", reading);
        }
    }

    public void Cue()
    {
        var guide = CaorenCupFirstRoundGuideAccess.TryGet();
        var recipients = HumanViewers().Where(p => !HideFor(guide?.ViewFor(p.SteamID))).ToArray();
        if (recipients.Length > 0) CaorenCupAudioAccess.Play("menu.click", recipients);
    }

    internal static bool HideFor(FirstRoundGuideView? guide) => guide?.ModeId == "chaos";

    private static IEnumerable<CCSPlayerController> HumanViewers() => Utilities.GetPlayers()
        .Where(player => player.IsValid && !player.IsBot && !player.IsHLTV && player.SteamID != 0);

    public void Hide() => Remove();
    public void Remove()
    {
        var old = _hud;
        _hud = null;
        _draw = null;
        _card = 0;
        _enabled.Clear();
        _themes.Clear();
        _guideReaders.Clear();
        _nextAudienceUpdate = 0;
        if (old is { IsValid: true }) old.Remove();
    }

    private void Class(string panel, string css, bool enabled = true)
    {
        if (enabled ? _enabled.Add((panel, css)) : _enabled.Remove((panel, css)))
            _hud!.SetHasClass(panel, css, enabled);
    }

    private void Bind(string panel, RevealCard card, bool result)
    {
        string theme = _draw?.FullGame == true ? card.Id : Themes[Array.IndexOf(RevealCard.Categories, card.Category)];
        if (_themes.TryGetValue(panel, out var previous) && previous != theme) Class(panel, previous, false);
        Class(panel, theme);
        _themes[panel] = theme;
        // As in the in-game menu, labels inherit their variables from the dialog panel.
        var hud = _hud!;
        hud.SetDialogVariableString("dialog", panel + "_title", card.Title);
        hud.SetDialogVariableString("dialog", panel + (result ? "_summary" : "_type"), result ? card.Summary : card.Category);
    }
}
