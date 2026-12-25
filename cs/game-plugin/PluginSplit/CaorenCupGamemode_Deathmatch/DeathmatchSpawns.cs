using System.Buffers;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Vector3 = System.Numerics.Vector3;

namespace CaorenCup.Gamemodes.Deathmatch;

internal static class DeathmatchSpawns
{
    internal readonly record struct Occupant(Vector3 Position, float EyeHeight);
    internal readonly record struct Landing(Vector3 Position, float Yaw);
    internal const int ProbeLimit = 24;
    private const float MinimumDistance = 320;
    private static readonly TraceOptions Collision = new() { InteractsWith = Masks.PlayerSolid };
    private static readonly TraceOptions Sight = new()
    {
        InteractsWith = Masks.Shot | Contents.BlockLos,
        InteractsExclude = Contents.Player | Contents.Npc | Contents.Hitbox | Contents.Window
    };

    // Only copy coordinates. Native nav handles stop being valid on map change.
    internal static Vector3[] ReadMap()
    {
        var cells = new Dictionary<(int, int, int), Vector3>();
        void Add(Vector point)
        {
            if (!float.IsFinite(point.X) || !float.IsFinite(point.Y) || !float.IsFinite(point.Z)) return;
            var cell = ((int)MathF.Floor(point.X / 112), (int)MathF.Floor(point.Y / 112), (int)MathF.Floor(point.Z / 80));
            cells.TryAdd(cell, new(point.X, point.Y, point.Z));
        }

        foreach (var area in CCSNavArea.GetAllNavAreas())
            if (area.Width >= 48 && area.Height >= 48)
                Add(area.Center);

        // Workshop maps may have only authored starts and no navigation mesh.
        foreach (var name in new[] { "info_deathmatch_spawn", "info_player_terrorist", "info_player_counterterrorist" })
            foreach (var spawn in Utilities.FindAllEntitiesByDesignerName<SpawnPoint>(name))
                if (spawn.IsValid && spawn.Enabled && spawn.AbsOrigin is { } origin)
                    Add(origin);
        return cells.Values.ToArray();
    }

    internal static Landing? Choose(Vector3[] points, int population, List<Occupant> others, Vector3? previous,
        Func<Vector3, Landing?> validate, Func<Occupant, Vector3, bool> covered, Random? random = null)
    {
        if (points.Length == 0) return null;
        var pool = ArrayPool<(float Cost, Vector3 Point)>.Shared;
        var buffer = pool.Rent(points.Length);
        try
        {
            return ChooseFrom(points, population, others, previous, validate, covered, buffer, random ?? Random.Shared);
        }
        finally
        {
            pool.Return(buffer);
        }
    }

    private static Landing? ChooseFrom(Vector3[] points, int population, List<Occupant> others, Vector3? previous,
        Func<Vector3, Landing?> validate, Func<Occupant, Vector3, bool> covered,
        Span<(float Cost, Vector3 Point)> ranked, Random random)
    {
        // With few people, concentrate around a live participant. With eight or more
        // allow the whole map and favor a wider gap to the nearest participant.
        var spread = Math.Clamp(population - 3, 0, 5);
        var near = 600 + spread * 100;
        var far = spread == 5 ? float.PositiveInfinity : 1200 + spread * 500;
        int count = 0;
        foreach (var point in points)
        {
            var closest = float.PositiveInfinity;
            foreach (var other in others)
                closest = Math.Min(closest, Vector3.DistanceSquared(point, other.Position));
            if (closest < MinimumDistance * MinimumDistance) continue;
            var distance = MathF.Sqrt(closest);
            var cost = random.NextSingle() * 360;
            if (others.Count != 0)
                cost += 2 * Math.Max(near - distance, 0) + Math.Max(distance - far, 0);
            if (previous is { } last && Vector3.DistanceSquared(point, last) < 240 * 240)
                cost += 2400;
            ranked[count++] = (cost, point);
        }

        // The rest of the rented buffer can contain points from another map.
        ranked = ranked[..count];
        ranked.Sort(static (a, b) => a.Cost.CompareTo(b.Cost));
        // Reserve a few probes outside the preferred band for open yards and blocked corridors.
        if (ranked.Length > ProbeLimit)
            for (var i = ProbeLimit - 6; i < ProbeLimit; i++)
            {
                var j = random.Next(i, ranked.Length);
                (ranked[i], ranked[j]) = (ranked[j], ranked[i]);
            }

        Landing? exposed = null;
        for (var i = 0; i < Math.Min(ProbeLimit, ranked.Length); i++)
        {
            if (validate(ranked[i].Point) is not { } landing) continue;
            var hidden = true;
            var closest = float.PositiveInfinity;
            foreach (var other in others)
            {
                closest = Math.Min(closest, Vector3.DistanceSquared(landing.Position, other.Position));
                if (closest < MinimumDistance * MinimumDistance) break;
            }
            if (closest < MinimumDistance * MinimumDistance) continue;
            foreach (var other in others)
            {
                if (covered(other, landing.Position)) continue;
                hidden = false;
                break;
            }
            if (hidden) return landing;
            if (closest >= 600 * 600) exposed ??= landing;
        }
        return exposed;
    }

    internal static bool HasCover(Occupant other, Vector3 point)
    {
        var eye = At(other.Position, other.EyeHeight);
        bool Blocked(float height)
        {
            var trace = Trace.TraceEndShape(eye, At(point, height), null, Sight);
            return !trace.IsAllSolid && trace.Fraction is > 0 and < 0.99f && !HitPlayer(trace);
        }
        return Blocked(64) && Blocked(40);
    }

    private static Vector At(Vector3 point, float height) => new(point.X, point.Y, point.Z + height);
    private static bool HitPlayer(TraceResult trace) => trace.HitEntity() is { IsValid: true, DesignerName: "player" };

    internal static Landing? Validate(Vector3 hint, CCSPlayerPawn? pawn)
    {
        var floor = Trace.TraceEndShape(At(hint, 20), At(hint, -28), pawn, Collision);
        if (floor.IsAllSolid || !(floor.Fraction is > 0 and < 1) || !(floor.Normal.Z is >= .7f and <= 1.01f)
            || HitPlayer(floor) || !(Math.Abs(floor.EndPos.Z - hint.Z) <= 16)) return null;

        var feet = new Vector3(hint.X, hint.Y, floor.EndPos.Z + 1);
        var origin = At(feet, 0);
        var min = new Vector(-16, -16, 0);
        var max = new Vector(16, 16, 72);
        var space = Trace.TraceHullShape(origin, At(feet, 1), min, max, pawn, Collision);
        if (space.IsAllSolid || !(space.Fraction is >= .99f and <= 1)) return null;

        // Face a clear exit, never a wall or the previous spawn's arbitrary direction.
        ReadOnlySpan<Vector3> directions = [Vector3.UnitX, Vector3.UnitY, -Vector3.UnitX, -Vector3.UnitY];
        float best = 0;
        Landing? result = null;
        var start = Random.Shared.Next(4);
        for (var i = 0; i < 4; i++)
        {
            var direction = (start + i) % 4;
            var path = Trace.TraceHullShape(origin, At(feet + directions[direction] * 128, 0), min, max, pawn, Collision);
            if (path.IsAllSolid || !(path.Fraction is >= .375f and <= 1) || path.Fraction <= best) continue;
            best = path.Fraction;
            result = new(feet, direction * 90);
            if (best >= .99f) break;
        }
        return result;
    }
}
