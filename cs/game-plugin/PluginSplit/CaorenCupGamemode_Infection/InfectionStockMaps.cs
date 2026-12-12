namespace CaorenCup.Gamemodes.Infection;

internal static class InfectionStockMaps
{
    internal static IReadOnlyList<string> All { get; } = Array.AsReadOnly(new[]
    {
        "de_dust2", "de_ancient", "de_anubis", "de_cache", "de_cbble", "de_inferno", "de_mirage", "de_nuke",
        "de_overpass", "de_train"
    });

    internal static bool IsKnown(string? name) => name is not null && All.Contains(name);

    internal static string ReadTerritoryPath(string moduleDirectory, string map)
    {
        if (!IsKnown(map)) throw new InvalidDataException($"生化不识别当前地图：{map}。");
        return Path.Combine(moduleDirectory, "maps", map + ".territory.json");
    }
}
