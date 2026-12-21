using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;
using Vec = System.Numerics.Vector3;

namespace CaorenCup.Gamemodes.Random;

// A round has one initial allocation, not a live population controller. Dead
// chickens keep their slots even while other initial placements are retried.
internal sealed class NeutralChickenPlan
{
    private const int Target = 10;
    private static readonly int[] Spacing = [480, 240, 96];
    private readonly List<Vec> _occupied;
    private readonly Queue<Vec> _sites;
    private int _remaining;
    private int _pass;
    private int _sitesLeftInPass;
    private int _attempts;

    internal NeutralChickenPlan(Vec[] sites, IEnumerable<Vec> existing, int killed)
    {
        _occupied = new(existing);
        _remaining = Target - _occupied.Count - killed;
        var shuffled = sites.ToArray();
        System.Random.Shared.Shuffle(shuffled);
        _sites = new(shuffled);
        _sitesLeftInPass = _sites.Count;
    }

    internal bool Finished => _remaining <= 0 || _sites.Count == 0 || _pass >= Spacing.Length || _attempts >= 80;

    // Limit expensive hull traces and entity creation to one site per tick.
    internal void Step(Func<Vec, bool> spawn)
    {
        while (!Finished)
        {
            var candidate = _sites.Dequeue();
            var gap = Spacing[_pass];
            var crowded = false;
            foreach (var other in _occupied)
            {
                if (Vec.DistanceSquared(other, candidate) >= gap * gap) continue;
                crowded = true;
                break;
            }
            if (crowded) _sites.Enqueue(candidate);
            if (--_sitesLeftInPass == 0)
            {
                _pass++;
                _sitesLeftInPass = _sites.Count;
            }
            if (crowded) continue;
            _attempts++;
            if (spawn(candidate))
            {
                _occupied.Add(candidate);
                _remaining--;
            }
            return;
        }
    }
}

public sealed partial class CaorenCupRandomPlugin
{
    private Vec[]? _neutralSites;
    private int _neutralMapRevision;
    private NeutralChickenPlan? _neutralPlan;
    private float _nextChickenCheck;

    // Cache only coordinates, never native nav handles. Query navigation during
    // map preparation, not on the tick where someone buys a card or starts a mode.
    private void PrepareNeutralSites()
    {
        int revision = ++_neutralMapRevision;
        Server.NextWorldUpdate(() =>
        {
            if (revision != _neutralMapRevision) return;
            try { _neutralSites = ReadNeutralSites(); }
            catch (Exception error)
            {
                Logger.LogWarning(error, "随机乱斗：中立鸡补刷点准备失败，本图保留原生中立鸡。");
                _neutralSites = [];
            }
        });
    }

    private Vec[] ReadNeutralSites()
    {
        var sites = new HashSet<Vec>();
        var starts = new List<Vec>();
        foreach (var name in new[] { "info_deathmatch_spawn", "info_player_terrorist", "info_player_counterterrorist" })
        foreach (var spawn in Utilities.FindAllEntitiesByDesignerName<SpawnPoint>(name))
        {
            if (!spawn.IsValid || !spawn.Enabled || spawn.AbsOrigin is not { } at) continue;
            var point = new Vec(at.X, at.Y, at.Z);
            if (!Finite(point)) continue;
            starts.Add(point);
            if (name == "info_deathmatch_spawn") sites.Add(point);
        }

        // Prefer plentiful authored deathmatch starts. Sparse and nonstandard
        // maps need additional walkable surfaces anchored to known starts.
        if (sites.Count >= 40) return sites.ToArray();
        try
        {
            var areas = CCSNavArea.GetAllNavAreas().Select(area => new ChickenSurface(
                Copy(area.Min), Copy(area.Max), Copy(area.Center))).ToArray();
            sites.UnionWith(ReachableChickenSites(areas, starts));
        }
        catch (Exception error)
        {
            Logger.LogWarning(error, "随机乱斗：无法读取地图导航，散养加餐改用地图预设的可达位置。");
        }
        // For custom maps without navigation, expand from known starts only
        // along clear, walkable corridors instead of guessing world coordinates.
        if (sites.Count < 20)
        {
            ReadOnlySpan<Vec> directions = [Vec.UnitX, -Vec.UnitX, Vec.UnitY, -Vec.UnitY];
            var anchors = starts.ToArray();
            System.Random.Shared.Shuffle(anchors);
            foreach (var at in anchors.Take(16))
            foreach (var direction in directions)
            {
                for (var distance = 48; distance <= 480; distance += 48)
                {
                    var point = at + direction * distance;
                    if (!ClearChickenRoute(point - direction * 48, point)) break;
                    if (distance >= 144) sites.Add(point);
                }
            }
        }
        return sites.ToArray();
    }

    private static bool Finite(Vec point) =>
        float.IsFinite(point.X) && float.IsFinite(point.Y) && float.IsFinite(point.Z);
    private static Vec Copy(Vector point) => new(point.X, point.Y, point.Z);

    internal readonly record struct ChickenSurface(Vec Min, Vec Max, Vec Center)
    {
        public bool Near(Vec point) => Vec.DistanceSquared(point, Vec.Clamp(point, Min, Max)) <= 48 * 48;

        public bool Touches(ChickenSurface other)
        {
            var overlap = Vec.Min(Max, other.Max) - Vec.Max(Min, other.Min);
            return overlap.Z >= -18 && overlap.X >= -4 && overlap.Y >= -4 && Math.Max(overlap.X, overlap.Y) >= 16;
        }
    }

    // Reject disconnected navigation islands. A sweep on X avoids comparing
    // distant pairs on large maps. Verify the final landing against live geometry.
    internal static IEnumerable<Vec> ReachableChickenSites(ChickenSurface[] surfaces, List<Vec> starts)
    {
        var sorted = surfaces.Where(s => Finite(s.Min) && Finite(s.Max) && Finite(s.Center))
            .OrderBy(s => s.Min.X).ToArray();
        var roots = Enumerable.Range(0, sorted.Length).ToArray();
        int Root(int index)
        {
            while (roots[index] != index)
            {
                roots[index] = roots[roots[index]];
                index = roots[index];
            }
            return index;
        }

        for (int i = 0; i < sorted.Length; i++)
        for (int j = i + 1; j < sorted.Length && sorted[j].Min.X <= sorted[i].Max.X + 4; j++)
            if (sorted[i].Touches(sorted[j])) roots[Root(j)] = Root(i);
        var connected = new HashSet<int>();
        for (int i = 0; i < sorted.Length; i++)
            if (starts.Exists(sorted[i].Near)) connected.Add(Root(i));
        for (int i = 0; i < sorted.Length; i++)
        {
            var size = sorted[i].Max - sorted[i].Min;
            if (size.X >= 48 && size.Y >= 48 && connected.Contains(Root(i))) yield return sorted[i].Center;
        }
    }

    private static readonly TraceOptions ChickenCollision = new() { InteractsWith = Masks.PlayerSolid };
    private static Vector Above(Vec point, float height) => new(point.X, point.Y, point.Z + height);
    private static bool ClearChickenRoute(Vec start, Vec end)
    {
        var path = Trace.TraceHullShape(Above(start, 2), Above(end, 2), new(-16, -16, 0), new(16, 16, 72), null, ChickenCollision);
        if (path.IsAllSolid || path.Fraction is not (>= .99f and <= 1)) return false;
        var floor = Trace.TraceEndShape(Above(end, 12), Above(end, -18), null, ChickenCollision);
        return !floor.IsAllSolid && floor.Fraction is > 0 and < 1 && floor.Normal.Z >= .7f;
    }

    private bool SpawnNeutralChicken(Vec hint)
    {
        if (ReferenceChickenLanding(Above(hint, 0), null) is not { } landing) return false;
        var point = Copy(landing);
        if (!Finite(point) || Math.Abs(point.Z - hint.Z) > 18) return false;
        ReadOnlySpan<Vec> directions = [Vec.UnitX, -Vec.UnitX, Vec.UnitY, -Vec.UnitY];
        foreach (var direction in directions)
        {
            if (!ClearChickenRoute(point, point + direction * 48)) continue;
            if (CreateReferenceChicken(landing, summoned: false) is not { } chicken) return false;
            _referenceNeutralChickens.Add(new(chicken.EntityHandle.Raw));
            return true;
        }
        return false;
    }

    private bool IsNeutralChicken(CChicken chicken) =>
        !_referenceSummonedChickens.Contains(chicken.EntityHandle.Raw) &&
        !chicken.Owner.IsValid && !chicken.Leader.IsValid &&
        chicken.OwnerEntity.Value is not { IsValid: true, DesignerName: "player" or "cs_player_controller" };

    private void EnsureReferenceNeutralChickens(CCSPlayerController[] players, float now)
    {
        if (_neutralPlan is null)
        {
            if (_neutralSites is null || now < _nextChickenCheck) return;
            _nextChickenCheck = now + .15f;
            if (!players.Any(player => _match.Level(Id(player), ReferenceBuffs.ChickenGrowth) > 0)) return;
            var occupied = new List<Vec>();
            foreach (var chicken in Utilities.FindAllEntitiesByDesignerName<CChicken>("chicken"))
            {
                if (!chicken.IsValid || chicken.DesignerName != "chicken" || chicken.Health <= 0) continue;
                TrackReferenceChicken(chicken);
                if (IsNeutralChicken(chicken) && chicken.AbsOrigin is { } at) occupied.Add(Copy(at));
            }
            _neutralPlan = new(_neutralSites, occupied, _referenceCountedChickens.Count);
        }
        if (!_neutralPlan.Finished) _neutralPlan.Step(SpawnNeutralChicken);
    }
}
