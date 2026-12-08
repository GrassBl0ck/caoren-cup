using System.Numerics;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Vector = CounterStrikeSharp.API.Modules.Utils.Vector;

namespace CaorenCup.Gamemodes.Infection;

// Neutral objects have no pawn to ignore. Keep this separate from R24's respawn and sight queries.
internal static class InfectionObjectTrace
{
    private static readonly TraceOptions Collision = new() { InteractsWith = Masks.PlayerSolid };

    internal static Vector? LocateClearGround(Vector3 hint)
    {
        if (!Finite(hint)) return null;
        var start = InfectionLiveNavigation.ToNative(hint + Vector3.UnitZ * 20);
        var end = InfectionLiveNavigation.ToNative(hint - Vector3.UnitZ * 28);
        var floor = Trace.TraceEndShape(start, end, null, Collision);
        if (floor.IsAllSolid || !(floor.Fraction is > 0 and < 1) || !(floor.Normal.Z is >= .7f and <= 1.01f) ||
            floor.HitEntity() is { IsValid: true, DesignerName: "player" }) return null;
        var feet = new Vector3(floor.EndPos.X, floor.EndPos.Y, floor.EndPos.Z + 1);
        if (!Finite(feet)) return null;
        var point = InfectionLiveNavigation.ToNative(feet);
        var clearance = Trace.TraceHullShape(point, InfectionLiveNavigation.ToNative(feet + Vector3.UnitZ),
            new(-16, -16, 0), new(16, 16, 72), null, Collision);
        return Clear(clearance) ? point : null;
    }

    internal static bool ClearContact(Vector from, Vector to, CCSPlayerPawn pawn)
        => Clear(Trace.TraceEndShape(from, to, pawn, Collision));

    private static bool Clear(TraceResult trace) => !trace.IsAllSolid && trace.Fraction is >= .99f and <= 1;
    private static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}
