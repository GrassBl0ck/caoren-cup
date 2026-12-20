using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Vec = System.Numerics.Vector3;

namespace CaorenCup.Gamemodes.Chaos;

// F07 moves an entire roster together, unlike a single deathmatch respawn.
// Plan against already reserved landings before moving any pawn.
internal static class IceSpawns
{
    internal readonly record struct Landing(Vec Position, float Yaw);
    internal readonly record struct Reservation(int Team, Landing Landing);
    private static readonly TraceOptions Solid = new() { InteractsWith = Masks.PlayerSolid };
    private static readonly TraceOptions Sight = new()
    {
        InteractsWith = Masks.Shot | Contents.BlockLos,
        InteractsExclude = Contents.Player | Contents.Npc | Contents.Hitbox | Contents.Window
    };

    // Snapshot only values while the map loads. GetAllNavAreas performs a
    // synchronous server-library scan; never call it on a live round boundary.
    internal readonly record struct Surface(Vec Min, Vec Max, Vec Center, Vec Normal)
    {
        public bool Contains(Vec point)
        {
            if (point.X < Min.X - 15 || point.X > Max.X + 15 || point.Y < Min.Y - 15 || point.Y > Max.Y + 15 ||
                point.Z < Min.Z - 18 || point.Z > Max.Z + 18) return false;
            float x = Math.Clamp(point.X, Min.X, Max.X);
            float y = Math.Clamp(point.Y, Min.Y, Max.Y);
            float z = Center.Z;
            if (Math.Abs(Normal.Z) > .0001f)
                z -= (Normal.X * (x - Center.X) + Normal.Y * (y - Center.Y)) / Normal.Z;
            return Vec.DistanceSquared(new Vec(x, y, z), point) <= 18 * 18;
        }
    }
    internal sealed record MapData(Vec[] Spawns, Surface[] Navigation)
    {
        public static readonly MapData Empty = new([], []);
    }

    internal static MapData ReadMap()
    {
        var surfaces = new List<Surface>();
        static Vec Copy(Vector point) => new(point.X, point.Y, point.Z);
        var cells = new Dictionary<(int, int, int), Vec>();
        void Add(Vector position)
        {
            if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z)) return;
            var key = ((int)MathF.Floor(position.X / 112), (int)MathF.Floor(position.Y / 112),
                (int)MathF.Floor(position.Z / 80));
            cells.TryAdd(key, new Vec(position.X, position.Y, position.Z));
        }

        foreach (var spawn in Utilities.FindAllEntitiesByDesignerName<SpawnPoint>("info_deathmatch_spawn"))
            if (spawn.IsValid && spawn.Enabled && spawn.AbsOrigin is { } origin) Add(origin);
        try
        {
            foreach (var area in CCSNavArea.GetAllNavAreas())
            {
                var center = area.Center;
                if (area.Width >= 48 && area.Height >= 48) Add(center);
                surfaces.Add(new(Copy(area.Min), Copy(area.Max), Copy(center), Copy(area.Normal)));
            }
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("[草台杯] 冰封标本：无法读取导航区，仅使用地图出生点。" + error.Message);
        }
        return new(cells.Values.ToArray(), surfaces.ToArray());
    }

    internal static Landing? Choose(Vec[] candidates, int team, List<Reservation> occupied, Random random,
        Func<Vec, Landing?> validate, Func<Vec, Vec, bool> covered)
    {
        // Favor widely separated starts, but avoid always choosing the same extremes of a map.
        var choices = new List<(Vec Point, float Rank)>(candidates.Length);
        foreach (var point in candidates)
        {
            float gap = 1400;
            foreach (var other in occupied)
                gap = Math.Min(gap, Vec.Distance(other.Landing.Position, point));
            if (gap >= 320) choices.Add((point, gap + random.NextSingle() * 360));
        }
        choices.Sort(static (a, b) => b.Rank.CompareTo(a.Rank));

        Landing? fallback = null;
        for (int i = 0; i < Math.Min(choices.Count, 24); i++)
        {
            if (validate(choices[i].Point) is not { } spot) continue;
            if (occupied.Any(other => Vec.Distance(other.Landing.Position, spot.Position) < 320)) continue;
            bool exposed = false, unsafeSight = false;
            foreach (var other in occupied)
            {
                if (other.Team == team || covered(other.Landing.Position, spot.Position)) continue;
                exposed = true;
                if (Vec.Distance(other.Landing.Position, spot.Position) < 600) { unsafeSight = true; break; }
            }
            if (!exposed) return spot;
            if (!unsafeSight) fallback ??= spot;
        }
        return fallback;
    }

    private static Vector At(Vec p, float offset) => new(p.X, p.Y, p.Z + offset);
    private static bool Covered(Vec a, Vec b)
    {
        bool Blocked(float height)
        {
            var trace = Trace.TraceEndShape(At(a, 64), At(b, height), null, Sight);
            return !trace.IsAllSolid && trace.Fraction is > 0 and < .99f;
        }
        return Blocked(64) && Blocked(40);
    }

    private static Landing? Validate(Vec hint, CCSPlayerPawn pawn)
    {
        // Same standing hull and floor tolerance as the deathmatch placement checks.
        var floor = Trace.TraceEndShape(At(hint, 20), At(hint, -28), pawn, Solid);
        if (floor.IsAllSolid || floor.Fraction is not (> 0 and < 1) || floor.Normal.Z is not (>= .7f and <= 1.01f)
            || floor.HitEntity()?.DesignerName == "player" || Math.Abs(floor.EndPos.Z - hint.Z) > 16) return null;

        var feet = new Vec(hint.X, hint.Y, floor.EndPos.Z + 1);
        var origin = At(feet, 0);
        var min = new Vector(-16, -16, 0);
        var max = new Vector(16, 16, 72);
        var hull = Trace.TraceHullShape(origin, At(feet, 1), min, max, pawn, Solid);
        if (hull.IsAllSolid || hull.Fraction < .99f) return null;

        ReadOnlySpan<Vec> directions = [Vec.UnitX, Vec.UnitY, -Vec.UnitX, -Vec.UnitY];
        int first = Random.Shared.Next(4);
        for (int i = 0; i < 4; i++)
        {
            int facing = (first + i) % 4;
            var exit = Trace.TraceHullShape(origin, At(feet + directions[facing] * 64, 0), min, max, pawn, Solid);
            if (!exit.IsAllSolid && exit.Fraction >= .75f) return new Landing(feet, facing * 90);
        }
        return null;
    }

    internal static void Scatter(Vec[] candidates, CCSPlayerController[] players, HashSet<uint> placed)
    {
        var roster = players.Where(p => p.PawnIsAlive && p.PlayerPawn.Value?.AbsOrigin != null).ToArray();
        var occupied = new List<Reservation>(roster.Length);
        foreach (var p in roster.Where(p => placed.Contains(p.PlayerPawn.Raw)))
        {
            var at = p.PlayerPawn.Value!.AbsOrigin!;
            occupied.Add(new(p.TeamNum, new(new(at.X, at.Y, at.Z), 0)));
        }
        roster = roster.Where(p => placed.Add(p.PlayerPawn.Raw)).ToArray();
        Random.Shared.Shuffle(roster);
        var plan = new List<(CCSPlayerPawn Pawn, Landing Spot)>();
        foreach (var p in roster)
        {
            var pawn = p.PlayerPawn.Value!;
            var spot = Choose(candidates, p.TeamNum, occupied, Random.Shared, hint => Validate(hint, pawn), Covered);
            if (spot is { } landing)
            {
                occupied.Add(new(p.TeamNum, landing));
                plan.Add((pawn, landing));
            }
            else
            {
                var home = pawn.AbsOrigin!;
                occupied.Add(new(p.TeamNum, new(new(home.X, home.Y, home.Z), 0)));
            }
        }
        foreach (var (pawn, landing) in plan)
            pawn.Teleport(At(landing.Position, 0), new QAngle(0, landing.Yaw, 0), new Vector(0, 0, 0));
        Console.WriteLine($"[草台杯] 冰封标本：地图候选 {candidates.Length}，安全分配 {plan.Count}/{roster.Length}。");
    }
}
