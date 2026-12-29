using System.Numerics;

namespace CaorenCup.Gamemodes.Infection;

internal static class InfectionNavigationCompatibility
{
    // File/config IDs are 1-based. Some native builds expose a complete 0-based sequence instead.
    internal static IReadOnlyDictionary<uint, T>? Bind<T>(InfectionTerritoryMap map, string currentMap,
        string? navigationSha256, int expectedCount, Func<IReadOnlyDictionary<uint, T>> readNative,
        Func<IReadOnlyDictionary<uint, T>, bool> matchesTopology)
    {
        IReadOnlyDictionary<uint, T>? verified = null;
        InfectionMapGate.Allows(map, currentMap, navigationSha256, _ =>
        {
            var native = readNative();
            if (expectedCount <= 0 || native.Count < expectedCount) return false;
            uint nativeBase = native.ContainsKey(0) ? 0u : 1u;
            var fileAreas = new Dictionary<uint, T>(expectedCount);
            // The engine can append round-only areas after the first guide.
            // Require an unbroken ID sequence, but never assign the new areas
            // to territories. Verify the entire stock prefix again each round.
            for (uint i = 0; i < (uint)native.Count; ++i)
            {
                if (!native.TryGetValue(i + nativeBase, out var area)) return false;
                if (i < expectedCount) fileAreas.Add(i + 1, area);
            }
            if (!matchesTopology(fileAreas)) return false;
            verified = fileAreas;
            return true;
        });
        return verified;
    }

    internal static bool MatchesGeometry(InfectionTerritoryMap map, Func<uint, Vector3, Vector3?> projectToArea,
        Func<IReadOnlyList<Vector3>> readNativeTOrigins)
    {
        if (!map.Portals.All(p => Near(p.FirstAreaId, p.FirstPosition) && Near(p.SecondAreaId, p.SecondPosition)) ||
            !map.Territories.SelectMany(z => z.SpawnCandidates).All(p => Near(p.AreaId, p.NavFloorCenter))) return false;

        // Native origins are spawn-entity markers, not ground positions. Match them one-to-one.
        var native = readNativeTOrigins();
        if (native.Count == 0 || native.Count != map.OfflineNativeTSpawns.Count || native.Any(p => !Finite(p))) return false;
        var used = new bool[native.Count];
        foreach (var spawn in map.OfflineNativeTSpawns)
        {
            var origin = ToVector(spawn.Origin);
            if (!Finite(origin)) return false;
            int match = -1;
            for (int i = 0; i < native.Count; ++i)
            {
                if (Vector3.DistanceSquared(origin, native[i]) > 1) continue;
                if (match != -1 || used[i]) return false;
                match = i;
            }
            if (match == -1) return false;
            used[match] = true;
        }
        return true;

        bool Near(int id, InfectionTerritoryPosition hint)
        {
            var point = ToVector(hint);
            if (projectToArea((uint)id, point) is not { } closest || !Finite(closest)) return false;
            var delta = closest - point;
            return delta.X * delta.X + delta.Y * delta.Y <= 4 * 4 && MathF.Abs(delta.Z) <= 16;
        }
    }

    private static Vector3 ToVector(InfectionTerritoryPosition p) => new((float)p.X, (float)p.Y, (float)p.Z);
    private static bool Finite(Vector3 p) => float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z);
}
