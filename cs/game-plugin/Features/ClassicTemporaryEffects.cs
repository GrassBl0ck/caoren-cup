using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;

namespace CaorenCup.Features;

internal sealed partial class ClassicScopedPresets
{
    private readonly HashSet<uint> _receivedThisRound = [];
    private ClassicShotKind? _roundShot;

    internal Action? TemporaryRule(int id, bool probe)
    {
        if (_rules.Active || ClassicPresetRules.Find(id.ToString()) is not {} rule) return null;
        if (probe) return () => {};
        _rules.Set(rule, new ClassicTarget(0), Server.TickCount);
        return () => { _rules.Remove(rule); Tick(); };
    }

    internal Action? TemporaryShots(int value, bool probe)
    {
        if (_roundShot != null || !Enum.IsDefined((ClassicShotKind)value)) return null;
        if (probe) return () => {};
        _roundShot=(ClassicShotKind)value;
        _receivedThisRound.Clear();
        return () => { _roundShot=null; _receivedThisRound.Clear(); _shots.Reclaim(); };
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
