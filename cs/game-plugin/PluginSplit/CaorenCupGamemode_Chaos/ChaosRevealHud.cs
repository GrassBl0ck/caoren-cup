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
    private RevealDraw? _pending;
    private bool _withStrip;
    private const int ResultSlots = 8; // Existing Panorama layout: result0 through result7.
    internal static RevealCard VisibleResult(RevealCard[] results, int index) =>
        index == ResultSlots - 1 && results.Length > ResultSlots
            ? new("更多修改", "完整词条见聊天栏。", "规则")
            : results[index];
    private int _card, _selected;
    private float _nextCard;
    private readonly HashSet<(string Panel, string Class)> _enabled = [];
    private readonly HashSet<uint> _guideReaders = [];
    private float _nextAudienceUpdate;

    public bool Prepare(RevealDraw draw, bool compact)
    {
        Remove();
        _hud = Utilities.CreateEntityByName<CCSCustomHudLayout>("custom_hud_layout");
        if (_hud == null) return false;
        _hud.StrLayout = "panorama/layout/custom_game/caoren_chaos_reveal.xml";
        _hud.DispatchSpawn();
        _pending = draw;
        _withStrip = !compact;
        _card = 0;
        _selected = Math.Min(draw.Results.Length, ResultSlots);
        _nextCard = Server.CurrentTime + .05f;
        return _hud.IsValid;
    }

    public bool AdvancePreparation(float now)
    {
        if (_hud is not { IsValid: true }) throw new InvalidOperationException("轮盘布局已被移除。");
        if (_pending is not { } draw) return true;
        if (now < _nextCard) return false;
        // Anchor to this tick: after a server hitch we never catch up by sending all remaining cards.
        _nextCard = now + .05f;
        int stripLength = _withStrip ? draw.Strip.Length : 0;
        if (_card < stripLength)
            Bind("slot" + _card, draw.Strip[_card], false);
        else
        {
            int result = _card - stripLength;
            Bind("result" + result, VisibleResult(draw.Results, result), true);
            Class("result" + result, "InGroup");
        }
        if (++_card < stripLength + _selected) return false;
        _pending = null;
        return true;
    }
    public void Show(bool compact)
    {
        _withStrip &= !compact;
        if (_selected > 2) Class("chaos", "Many");
        if (compact) Class("chaos", "Compact");
        RefreshAudience(Server.CurrentTime);
        Class("chaos", "Visible");
    }
    public void StartFirst() => Class("track", "First");
    public void PinFirst()
    {
        Class("slot" + RevealDraw.FirstStop, "Picked");
        Class("result0", "Revealed");
    }
    public void StartSecond() => Class("track", "Second");
    public void ShowResults()
    {
        if (_withStrip) Class("slot" + (_selected == 2 ? RevealDraw.SecondStop : RevealDraw.FirstStop), "Picked");
        for (int i = 0; i < _selected; i++) Class("result" + i, "Revealed");
    }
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
        _pending = null;
        _enabled.Clear();
        _guideReaders.Clear();
        _nextAudienceUpdate = 0;
        if (old is { IsValid: true }) old.Remove();
    }

    private void Class(string panel, string css)
    {
        if (_enabled.Add((panel, css))) _hud!.SetHasClass(panel, css, true);
    }

    private void Bind(string panel, RevealCard card, bool result)
    {
        Class(panel, Themes[Array.IndexOf(RevealCard.Categories, card.Category)]);
        // As in the in-game menu, labels inherit their variables from the dialog panel.
        var hud = _hud!;
        hud.SetDialogVariableString("dialog", panel + "_title", card.Title);
        hud.SetDialogVariableString("dialog", panel + (result ? "_summary" : "_type"), result ? card.Summary : card.Category);
    }
}
