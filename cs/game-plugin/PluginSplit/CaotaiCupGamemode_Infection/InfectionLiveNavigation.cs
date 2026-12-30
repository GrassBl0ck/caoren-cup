using System.Numerics;
using Vector = CounterStrikeSharp.API.Modules.Utils.Vector;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaotaiCup.Gamemodes.Infection;

// Each round binds the verified face outlines to the current native mesh.
// Never retain native area pointers across rounds.
internal sealed class InfectionLiveNavigation
{
    private const float CellSize = 128, Step = 12, MaximumStepZ = 20;
    private readonly InfectionTerritoryMap _map;
    private readonly InfectionHomeRules _home;
    private readonly record struct Bounds(Vector3[] Face, uint FileAreaId, string Zone, Vector3 Min, Vector3 Max);
    private readonly Dictionary<(int, int), List<Bounds>> _cells = [];
    private readonly InfectionNavigationSurface.ProjectFloor _projection;
    private readonly (Vector3 Inside, Vector3 Outside, string OutsideZone)[] _homeExits;
    internal IReadOnlyDictionary<uint, CCSNavArea> FileAreas { get; }
    private static readonly Vector2[] Directions = Enumerable.Range(0, 16).Select(i =>
        new Vector2(MathF.Cos(i * MathF.Tau / 16), MathF.Sin(i * MathF.Tau / 16))).ToArray();
    private static readonly TraceOptions Obstructions = new() { InteractsWith = Masks.PlayerSolid | Contents.BlockLos,
        InteractsExclude = Contents.Player | Contents.Npc | Contents.Hitbox };

    internal InfectionLiveNavigation(InfectionTerritoryMap map, InfectionHomeRules home,
        IReadOnlyDictionary<uint, CCSNavArea> fileAreas, IReadOnlyDictionary<uint, Vector3[]> polygons)
    {
        _map = map;
        _home = home;
        _projection = TryFloor;
        FileAreas = fileAreas;
        _homeExits = map.Portals.Where(p => p.FirstTerritoryId == home.Territory || p.SecondTerritoryId == home.Territory)
            .Select(p => p.FirstTerritoryId == home.Territory ? (To3(p.FirstPosition), To3(p.SecondPosition), p.SecondTerritoryId)
                : (To3(p.SecondPosition), To3(p.FirstPosition), p.FirstTerritoryId)).ToArray();
        foreach (var (fileAreaId, area) in fileAreas)
        {
            string zone = map.TerritoryIdByArea.GetValueOrDefault(checked((int)fileAreaId)) ?? string.Empty;
            var face = polygons[fileAreaId];
            var min = face[0];
            var max = face[0];
            foreach (var v in face)
            {
                min = Vector3.Min(min, v);
                max = Vector3.Max(max, v);
            }
            var liveMin = To3(area.Min);
            var liveMax = To3(area.Max);
            if (!MatchesExtent(min, liveMin) || !MatchesExtent(max, liveMax) ||
                liveMin.X > liveMax.X || liveMin.Y > liveMax.Y || liveMin.Z > liveMax.Z ||
                Vector3.DistanceSquared(liveMin, liveMax) > 8192 * 8192)
                throw new InvalidDataException($"Invalid live nav extent for file area {fileAreaId}.");
            if (!InfectionNavigationSurface.HasFloor(face))
            {
                if (map.Portals.Any(p => p.FirstAreaId == fileAreaId || p.SecondAreaId == fileAreaId) ||
                    map.OfflineNativeTSpawns.Any(p => p.AreaId == fileAreaId) ||
                    map.Territories.Any(t => t.AnchorAreaId == fileAreaId || t.SpawnCandidates.Any(p => p.AreaId == fileAreaId)))
                    throw new InvalidDataException($"Navigation area {fileAreaId} has no walkable floor.");
                continue;
            }
            for (int x = Cell(min.X - 20); x <= Cell(max.X + 20); ++x)
            for (int y = Cell(min.Y - 20); y <= Cell(max.Y + 20); ++y)
            {
                if (!_cells.TryGetValue((x, y), out var list)) _cells[(x, y)] = list = [];
                list.Add(new(face, fileAreaId, zone, min, max));
            }
        }
    }

    private static bool MatchesExtent(Vector3 file, Vector3 live) =>
        Finite(file) && Finite(live) && XYDistanceSquared(file, live) <= 16 && MathF.Abs(file.Z - live.Z) <= 16;

    internal static bool Matches(InfectionTerritoryMap map, IReadOnlyDictionary<uint, CCSNavArea> fileAreas) =>
        map.TerritoryIdByArea.Keys.All(id => fileAreas.ContainsKey((uint)id)) &&
        InfectionNavigationCompatibility.MatchesGeometry(map,
            (id, point) => fileAreas.TryGetValue(id, out var area) ? To3(area.GetClosestPoint(ToNative(point))) : null,
            () => Utilities.FindAllEntitiesByDesignerName<CBaseEntity>("info_player_terrorist")
                .Select(entity => entity is { IsValid: true, AbsOrigin: { } origin } ? To3(origin) : new Vector3(float.NaN))
                .ToArray());

    internal string? TerritoryAt(CCSPlayerPawn pawn) =>
        TryPawnFloor(pawn, out _, out _, out var zone) ? zone : null;

    private bool TryPawnFloor(CCSPlayerPawn pawn, out Vector3 origin, out Vector3 floor, out string zone)
    {
        origin = floor = default;
        zone = string.Empty;
        if (pawn.AbsOrigin is not { } feet) return false;
        origin = To3(feet);
        return TryFloor(origin, 12, 24, out floor, out zone, out _) &&
            (XYDistanceSquared(origin, floor) <= 4 || Unobstructed(origin, floor, pawn));
    }

    internal IReadOnlyDictionary<string, InfectionTerritoryPresence> Sample(IEnumerable<(CCSPlayerPawn Pawn, InfectionTerritoryPresence Presence)> players, float radius)
    {
        var result = new Dictionary<string, InfectionTerritoryPresence>(StringComparer.Ordinal);
        foreach (var (pawn, side) in players)
        {
            if (!TryPawnFloor(pawn, out var origin, out var start, out var zone)) continue;
            result[zone] = result.GetValueOrDefault(zone) | side;
            if (!NeighborInRange(start, radius, zone)) continue;
            foreach (var direction in Directions)
            {
                var last = start;
                var lastZone = zone;
                var spoke = new Vector3(direction, 0);
                for (float distance = Math.Min(Step, radius); ; distance = Math.Min(distance + Step, radius))
                {
                    var probe = start + spoke * distance;
                    probe.Z = last.Z;
                    if (!TryFloor(probe, 2, MaximumStepZ, out var floor, out var nextZone, out _) ||
                        MathF.Abs(floor.Z - start.Z) > 36 || (lastZone != nextZone && !HasLink(lastZone, nextZone))) break;
                    // Only credit another zone after a continuous walkable nav projection and a clear
                    // volume from the player. A wall, a gap, or another floor is never a radius shortcut.
                    if (nextZone != zone && (result.GetValueOrDefault(nextZone) & side) == 0 &&
                        Unobstructed(origin, floor, pawn)) result[nextZone] = result.GetValueOrDefault(nextZone) | side;
                    last = floor;
                    lastZone = nextZone;
                    if (distance >= radius) break;
                }
            }
        }
        return result;
    }

    internal bool CanUse(InfectionTerritoryPortal portal) => TryCrossing(portal, out _, out _) &&
        Unobstructed(To3(portal.FirstPosition), To3(portal.SecondPosition), null);

    internal bool TryCrossing(InfectionTerritoryPortal portal, out Vector3 first, out Vector3 second) =>
        InfectionNavigationSurface.TryCrossing(portal, _projection, MaximumStepZ, out first, out second);

    internal bool IsLanding(InfectionSpawnCandidate point, Vector landing) =>
        TryFloor(To3(landing), 4, 16, out _, out var zone, out var fileAreaId) && zone == point.TerritoryId && fileAreaId == (uint)point.AreaId;

    internal float GuardDepth(CCSPlayerPawn pawn)
    {
        if (pawn.AbsOrigin is not { } origin || !TryFloor(To3(origin), 4, 22, out var feet, out var zone, out _) || zone != _home.Territory) return 0;
        var distance = _homeExits.Min(p => Vector3.Distance(feet, p.Inside));
        return Math.Clamp((distance - 28) / _home.BufferDepth, 0, 1);
    }

    internal float HomeProximity(CCSPlayerPawn pawn)
    {
        if (pawn.AbsOrigin is not { } origin || !TryFloor(To3(origin), 4, 24, out var feet, out var zone, out _)) return 0;
        if (zone == _home.Territory) return 1;
        float result = 0;
        foreach (var exit in _homeExits)
        {
            if (exit.OutsideZone != zone || MathF.Abs(feet.Z - exit.Outside.Z) > 32) continue;
            float proximity = 1 - Vector3.Distance(feet, exit.Outside) / _home.ProtectionRange;
            if (proximity > result && Unobstructed(feet, exit.Inside, pawn)) result = proximity;
        }
        return result;
    }

    private bool HasLink(string first, string second) => _map.ById[first].Neighbors.Contains(second, StringComparer.Ordinal);

    private bool NeighborInRange(Vector3 position, float radius, string zone)
    {
        for (int x = Cell(position.X - radius); x <= Cell(position.X + radius); ++x)
        for (int y = Cell(position.Y - radius); y <= Cell(position.Y + radius); ++y)
            if (_cells.TryGetValue((x, y), out var areas))
                foreach (var a in areas)
                    if (a.Zone.Length > 0 && a.Zone != zone && NearBounds(a, position, radius, 36) && HasLink(zone, a.Zone)) return true;
        return false;
    }

    private static bool NearBounds(Bounds a, Vector3 p, float h, float v) =>
        p.X >= a.Min.X - h && p.X <= a.Max.X + h && p.Y >= a.Min.Y - h && p.Y <= a.Max.Y + h &&
        p.Z >= a.Min.Z - v && p.Z <= a.Max.Z + v;

    private bool TryFloor(Vector3 position, float horizontal, float vertical, out Vector3 floor, out string zone, out uint fileAreaId)
    {
        floor = default; zone = string.Empty; fileAreaId = 0;
        if (!Finite(position) || !_cells.TryGetValue((Cell(position.X), Cell(position.Y)), out var options)) return false;
        var best = float.PositiveInfinity;
        foreach (var option in options)
        {
            if (!NearBounds(option, position, horizontal, vertical)) continue;
            var p = InfectionNavigationSurface.ClosestPoint(option.Face, position);
            float xy = XYDistanceSquared(position, p), z = MathF.Abs(position.Z - p.Z);
            if (!Finite(p) || xy > horizontal * horizontal || z > vertical) continue;
            float score = xy + z * z * 2;
            // Prefer unmapped space on an exact tie, rather than taking credit beyond the catalog.
            if (score > best || (score == best && (option.Zone.Length != 0 || zone.Length == 0))) continue;
            best = score; floor = p; zone = option.Zone; fileAreaId = option.FileAreaId;
        }
        return fileAreaId != 0 && zone.Length != 0;
    }

    private static bool Unobstructed(Vector3 feet, Vector3 target, CCSPlayerPawn? ignore)
    {
        var raise = Vector3.UnitZ * 30;
        var trace = Trace.TraceHullShape(ToNative(feet + raise), ToNative(target + raise), new(-10, -10, -10), new(10, 10, 14), ignore, Obstructions);
        return !trace.IsAllSolid && trace.Fraction is >= .99f and <= 1;
    }
    private static int Cell(float point) => (int)MathF.Floor(point / CellSize);
    private static float XYDistanceSquared(Vector3 a, Vector3 b) => Vector2.DistanceSquared(new(a.X, a.Y), new(b.X, b.Y));
    private static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
    internal static Vector3 To3(InfectionTerritoryPosition v) => new((float)v.X, (float)v.Y, (float)v.Z);
    internal static Vector3 To3(Vector v) => new(v.X, v.Y, v.Z);
    internal static Vector ToNative(Vector3 v) => new(v.X, v.Y, v.Z);
}
