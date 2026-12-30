using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaotaiCup.Gamemodes.Infection;

internal static class InfectionSpawnTrace
{
    private const float FloorProbeUp = 20;
    private const float FloorProbeDown = 28;
    private const float MaximumNavZError = 16;
    private const float ClearTrace = 0.99f;
    private const float PlayerRadius = 16;
    private static readonly TraceOptions Collision = new() { InteractsWith = Masks.PlayerSolid };
    private static readonly TraceOptions Sight = new()
    {
        InteractsWith = Masks.Shot | Contents.BlockLos,
        InteractsExclude = Contents.Player | Contents.Npc | Contents.Hitbox | Contents.Window,
    };

    // Enumerate once for the active round, never cache native area objects across map changes.
    internal static IReadOnlyDictionary<uint, CCSNavArea> ReadCurrentMap()
        => CCSNavArea.GetAllNavAreas().ToDictionary(area => area.Id);

    // An invalid or mismatched navigation ID cannot promote an unverified point to a spawn.
    // Call on the CS2 game thread, after confirming the active map belongs to this catalog.
    internal static Vector? LocateClearSpawn(CCSPlayerPawn player, CCSNavArea area, Vector hint,
        IReadOnlyList<CCSPlayerPawn> livePlayers, IReadOnlyList<CCSPlayerPawn> guards, float minimumGuardDistance)
    {
        if (!player.IsValid || !Finite(hint) || !float.IsFinite(minimumGuardDistance) || minimumGuardDistance < 0 ||
            !area.ContainsPoint(hint, MaximumNavZError))
            return null;

        var start = new Vector(hint.X, hint.Y, hint.Z + FloorProbeUp);
        var end = new Vector(hint.X, hint.Y, hint.Z - FloorProbeDown);
        var floor = Trace.TraceEndShape(start, end, player, Collision);
        if (floor.IsAllSolid || !(floor.Fraction is > 0 and < 1) ||
            !(floor.Normal.Z is >= .7f and <= 1.01f) || HitPlayer(floor))
            return null;

        var point = new Vector(floor.EndPos.X, floor.EndPos.Y, floor.EndPos.Z + 1);
        if (!Finite(point) || !area.ContainsPoint(point, MaximumNavZError))
            return null;

        var min = new Vector(-PlayerRadius, -PlayerRadius, 0);
        var max = new Vector(PlayerRadius, PlayerRadius, 72);
        if (!ClearAt(point))
        {
            // A center ray can leave the uphill corners of a standing hull in
            // the ramp. Sweep down onto that ramp, never onto a different ledge.
            if (floor.Normal.Z >= .999f) return null;
            var above = new Vector(point.X, point.Y, point.Z + MaximumNavZError - 2);
            var support = Trace.TraceHullShape(above, point, min, max, player, Collision);
            if (support.IsAllSolid || !(support.Fraction is > 0 and < 1) || HitPlayer(support) ||
                !SameRamp(new(floor.Normal.X, floor.Normal.Y, floor.Normal.Z),
                    new(support.Normal.X, support.Normal.Y, support.Normal.Z), support.EndPos.Z - floor.EndPos.Z))
                return null;
            point = new Vector(point.X, point.Y, support.EndPos.Z + 1);
            if (!Finite(point) || !area.ContainsPoint(point, MaximumNavZError) || !ClearAt(point)) return null;
        }

        bool ClearAt(Vector feet)
        {
            var up = new Vector(feet.X, feet.Y, feet.Z + 1);
            var trace = Trace.TraceHullShape(feet, up, min, max, player, Collision);
            return !trace.IsAllSolid && trace.Fraction is >= ClearTrace and <= 1;
        }

        foreach (var other in livePlayers)
        {
            if (!AliveOther(other, player)) continue;
            if (other.AbsOrigin is not { } feet || !Finite(feet)) return null;
            if (HorizontalDistanceSquared(feet, point) < 36 * 36 && Math.Abs(feet.Z - point.Z) < 72)
                return null;
        }

        foreach (var guard in guards)
        {
            if (!AliveOther(guard, player)) continue;
            if (guard.AbsOrigin is not { } feet || !Finite(feet) ||
                DistanceSquared(feet, point) < minimumGuardDistance * minimumGuardDistance)
                return null;

            var eye = new Vector(feet.X, feet.Y, feet.Z + guard.ViewOffset.Z);
            if (!Finite(eye) || !HasCover(guard, eye, point, 40) || !HasCover(guard, eye, point, 64))
                return null;
        }

        return point;
    }

    internal static bool SameRamp(System.Numerics.Vector3 ground, System.Numerics.Vector3 support, float rise)
    {
        if (!(ground.Z is >= .7f and < .999f) || !(support.Z is >= .7f and <= 1.01f) ||
            !(rise is > 0 and < MaximumNavZError)) return false;

        // Highest corner of the square footprint on the center ray's plane.
        float expected = PlayerRadius * (MathF.Abs(ground.X) + MathF.Abs(ground.Y)) / ground.Z;
        return (ground - support).LengthSquared() <= .0004f && MathF.Abs(rise - expected) <= .5f;
    }

    private static bool HasCover(CCSPlayerPawn guard, Vector from, Vector point, float height)
    {
        var trace = Trace.TraceEndShape(from, new Vector(point.X, point.Y, point.Z + height), guard, Sight);
        // Neither a failed trace nor a moving player between guard and target certifies cover.
        return !trace.IsAllSolid && trace.Fraction is > 0 and < ClearTrace && !HitPlayer(trace);
    }

    // The SDK returns CEntityInstance, not a typed CCSPlayerPawn, for a trace hit.
    private static bool HitPlayer(TraceResult trace) => trace.HitEntity() is { IsValid: true, DesignerName: "player" };

    private static bool AliveOther(CCSPlayerPawn other, CCSPlayerPawn player) => other.IsValid && other.Health > 0 &&
        other.EntityHandle.Raw != player.EntityHandle.Raw;

    private static bool Finite(Vector v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    private static float HorizontalDistanceSquared(Vector one, Vector other)
        => (one.X - other.X) * (one.X - other.X) + (one.Y - other.Y) * (one.Y - other.Y);

    private static float DistanceSquared(Vector one, Vector other)
        => HorizontalDistanceSquared(one, other) + (one.Z - other.Z) * (one.Z - other.Z);
}
