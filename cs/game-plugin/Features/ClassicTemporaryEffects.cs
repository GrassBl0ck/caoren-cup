using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;

namespace CaorenCup.Features;

internal sealed partial class ClassicScopedPresets
{
    private readonly HashSet<uint> _receivedThisRound = [];
    private ClassicShotKind? _roundShot;

    // G13's RoundInventory owns the loan and every refill, including round cleanup.
    private bool _managedDecoy;

    internal Action? TemporaryRule(int id, bool probe, bool managedDecoy = false)
    {
        if (ClassicPresetRules.Find(id.ToString()) is not {} rule) return null;
        if (probe) return () => {};
        var restore = _rules.Override(rule, Server.TickCount);
        _managedDecoy = managedDecoy && id == 8;
        return () => { _managedDecoy = false; restore(); Tick(); };
    }

    internal Action? TemporaryShots(int value, bool probe)
    {
        if (_roundShot != null || !Enum.IsDefined((ClassicShotKind)value)) return null;
        if (probe) return () => {};
        _roundShot=(ClassicShotKind)value;
        _receivedThisRound.Clear();
        return () => { _roundShot=null; _receivedThisRound.Clear(); _shots.Reclaim(); };
    }

    internal void ResetChaosShot(CCSPlayerController? player)
    {
        if (_roundShot==null) return;
        if (player==null)
        {
            _receivedThisRound.Clear();
            _shots.Reclaim();
            return;
        }
        _receivedThisRound.Remove(player.EntityHandle.Raw);
        _shots.EndLife(player.PlayerPawn.Raw);
        SupplyShot(player);
    }

    private void SupplyRoundShots()
    {
        if (_roundShot == null) return;
        foreach (var p in Utilities.GetPlayers()) SupplyShot(p);
    }
    private void SupplyShot(CCSPlayerController p)
    {
        if (_roundShot is {} k && p.IsValid && p.PawnIsAlive && p.TeamNum is 2 or 3
            && !_receivedThisRound.Contains(p.EntityHandle.Raw) && _shots.Give(p, k, temporary: true))
            _receivedThisRound.Add(p.EntityHandle.Raw);
    }
}
