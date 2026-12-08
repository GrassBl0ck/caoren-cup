using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Extensions;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Gamemodes.Infection;

/// <summary>Passive, per-recipient display for the infection plugin; call on the game thread.</summary>
internal sealed class InfectionHud(Action<string, Exception>? warn = null)
{
    private InfectionHudSession _session = new(new CssSurface(), warn);

    internal void StartRound(double now, bool layoutAvailable = true) => _session.StartRound(now, layoutAvailable);

    // For OnMapEnd only: the engine will destroy the old world. Do not resolve a saved handle in the new one.
    internal void Stop(double now, bool mapEnding = false)
    {
        _session.Stop(now);
        if (mapEnding) _session = new(new CssSurface(), warn);
    }

    internal void ForgetSlot(int slot, double now) => _session.ForgetSlot(slot, now);

    // Pass a complete roster, with observers marked as such, and only current leases for the player's own pawn.
    // Null round deactivates the HUD; idle pulses let the module finish/retry deferred removal.
    internal void Pulse(double now, InfectionHudRound? round, IReadOnlyList<InfectionHudPlayer> players) =>
        _session.Pulse(now, round, players);

    private sealed class CssSurface : IInfectionHudSurface
    {
        private CHandle<CCSCustomHudLayout>? _owned;

        private CCSCustomHudLayout? Layout => _owned?.Value is { IsValid: true } hud &&
            hud.EntityHandle.Raw == _owned.Raw ? hud : null;

        public bool IsAlive => Layout is not null;

        public void Create()
        {
            var hud = Utilities.CreateEntityByName<CCSCustomHudLayout>("custom_hud_layout");
            if (hud is not { IsValid: true }) throw new InvalidOperationException("无法创建 custom_hud_layout。");
            _owned = new(hud.EntityHandle.Raw);
            hud.StrLayout = InfectionHudSession.Layout;
            hud.DispatchSpawn();
            if (Layout is null) throw new InvalidOperationException("custom_hud_layout 未成功附着。");
        }

        // Do not scan by classname or remove an entity that another plugin or the map created.
        public void Remove() => Layout?.Remove();

        public void SetClass(InfectionHudRecipient player, string panel, string name, bool enabled) =>
            CurrentLayout().SetHasClassForPlayer(CurrentPlayer(player), panel, name, enabled);

        public void SetText(InfectionHudRecipient player, string panel, string name, string value) =>
            CurrentLayout().SetDialogVariableStringForPlayer(CurrentPlayer(player), panel, name, value);

        private CCSCustomHudLayout CurrentLayout() => Layout ??
            throw new InvalidOperationException("自有 custom_hud_layout 已失效。");

        private static CCSPlayerController CurrentPlayer(InfectionHudRecipient recipient)
        {
            var current = Utilities.GetPlayerFromSlot(recipient.Slot);
            if (current is not { IsValid: true, Connected: PlayerConnectedState.Connected, IsBot: false, IsHLTV: false } ||
                current.EntityHandle.Raw != recipient.ControllerHandle)
                throw new InvalidOperationException("生化 HUD 接收者已断开或被替换。");
            return current;
        }
    }
}
