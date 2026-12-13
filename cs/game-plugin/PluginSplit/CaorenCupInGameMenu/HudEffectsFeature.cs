using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Timers;

namespace CaorenCup.Features.InGameMenu;

public sealed partial class CaorenCupInGameMenuPlugin
{
    private readonly CustomHudMenuSurface _effectsHud = new("panorama/layout/custom_game/caoren_hud_effects.xml");
    private readonly Dictionary<int, HudEffectsView> _effectsViews = [];
    private long _nextHudDiagnostic;

    private void RegisterHudEffects()
    {
        CaorenCupVisualEffects.HudChanged += OnHudEffectsChanged;
        AddTimer(.1f, RefreshHudEffectClocks, TimerFlags.REPEAT);
    }

    private void OnHudEffectsChanged(int slot)
    {
        if (slot is < 0 or >= 64) return;
        try
        {
            var player = Utilities.GetPlayerFromSlot(slot);
            if (player == null || !IsHuman(player))
            {
                _effectsViews.Remove(slot);
                return;
            }
            RefreshHudEffects(player);
        }
        catch (Exception error)
        {
            // An invalidated entity may disappear during a map change. Retry on the next snapshot.
            var now = Environment.TickCount64;
            if (now < _nextHudDiagnostic) return;
            _nextHudDiagnostic = now + 30000;
            Console.Error.WriteLine($"[草台杯] 个人状态显示失败：{error.Message}");
        }
    }

    private void RefreshHudEffectClocks()
    {
        if (_effectsViews.Count == 0 && !_effectsHud.IsAlive) return;
        if (CaorenCupVisualEffects.CurrentRound("random") == 0 && CaorenCupVisualEffects.CurrentRound("chaos") == 0)
        {
            ClearHudEffects();
            return;
        }
        // Snapshot the slots: entity recreation may invalidate the entire paint cache.
        Span<int> slots = stackalloc int[64];
        var count = 0;
        foreach (var (slot, view) in _effectsViews)
            if (view.Active) slots[count++] = slot;
        foreach (var slot in slots[..count]) OnHudEffectsChanged(slot);
    }

    private void RefreshHudEffects(CCSPlayerController player)
    {
        var viewer = VisualPlayer.From(player);
        _effectsViews.TryGetValue(viewer.Slot, out var view);
        if (view != null && view.Controller != viewer.Controller)
        {
            _effectsViews.Remove(viewer.Slot);
            view = null;
        }

        var snapshot = _enabled && player.TeamNum is 2 or 3 ? CaorenCupVisualEffects.Snapshot(viewer) : [];
        if (snapshot.Count == 0)
        {
            view?.Hide(_effectsHud, player);
            return;
        }

        var combat = _combatViews.GetValueOrDefault(player.SteamID);
        if (OtherMenuOwnsInput(player) || combat?.Held == true || _whiteCombatViews.Contains(player.SteamID))
        {
            // Do not queue old hits. When the menu closes read only what is still active.
            view ??= _effectsViews[viewer.Slot] = new(viewer.Controller);
            view.Hide(_effectsHud, player, suspended: true);
            return;
        }

        var items = HudEffectsPresentation.Build(snapshot, viewer, Server.CurrentTime,
            CaorenCupVisualEffects.CurrentRound("random"), CaorenCupVisualEffects.CurrentRound("chaos"));
        if (items.Count == 0)
        {
            view?.Hide(_effectsHud, player);
            return;
        }
        if (!_effectsHud.IsAlive)
        {
            _effectsViews.Clear();
            view = null;
            _effectsHud.EnsureEntity();
            if (!_effectsHud.IsAlive) return;
        }
        view ??= _effectsViews[viewer.Slot] = new(viewer.Controller);
        view.Show(_effectsHud, player, items, combat?.LowerEffects == true);
    }

    private void DisconnectHudEffects(CCSPlayerController player)
    {
        if (!_effectsViews.TryGetValue(player.Slot, out var view) || view.Controller != player.EntityHandle.Raw) return;
        _effectsViews.Remove(player.Slot);
        view.Hide(_effectsHud, player);
    }

    private void ClearHudEffects()
    {
        _effectsViews.Clear();
        _effectsHud.RemoveEntity();
    }
}

// Cached per controller and HUD entity, never per Steam account across reconnects.
internal sealed class HudEffectsView(uint controller)
{
    private readonly HudPaint _paint = new();
    private readonly HudEffectItem[] _items = new HudEffectItem[HudEffectsPresentation.Capacity];
    private int _count;
    internal uint Controller { get; } = controller;
    internal bool Active { get; private set; }

    internal void Show(IMenuHudSurface surface, CCSPlayerController player,
        IReadOnlyList<HudEffectItem> items, bool lower)
    {
        Active = true;
        _paint.Style(surface, player, "dialog", "position", lower ? "LowerStrip" : "");
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            if (i < _count && item == _items[i]) continue;
            var id = $"effect_{i}";
            _paint.Text(surface, player, id + "_clock", item.Clock);
            if (i < _count && item.Clock.Length > 0 && _items[i].Clock.Length > 0 &&
                _items[i] == item with { Clock = _items[i].Clock })
            {
                _items[i] = item;
                continue;
            }
            _paint.Text(surface, player, id + "_text", item.Text);
            _paint.Style(surface, player, id, "clock", item.Clock.Length == 0 ? "NoClock" : "");
            _paint.Glyph(surface, player, id + "_icon", item.Icon, "");
            _paint.Style(surface, player, id, "tone", item.Tone);
            _paint.Style(surface, player, id, "visible", "EffectVisible");
            _items[i] = item;
        }
        Trim(surface, player, items.Count);
        _paint.Style(surface, player, "dialog", "visible", "EffectsVisible");
    }

    internal void Hide(IMenuHudSurface surface, CCSPlayerController player, bool suspended = false)
    {
        _paint.Style(surface, player, "dialog", "visible", "");
        Trim(surface, player, 0);
        Active = suspended;
    }

    private void Trim(IMenuHudSurface surface, CCSPlayerController player, int count)
    {
        for (var i = count; i < _count; i++)
        {
            var id = $"effect_{i}";
            _paint.Style(surface, player, id, "visible", "");
        }
        _count = count;
    }
}
