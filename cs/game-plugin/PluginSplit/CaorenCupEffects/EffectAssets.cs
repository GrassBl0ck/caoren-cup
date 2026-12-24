using CaorenCup.Contracts;

namespace CaorenCup.Effects;

internal static class EffectAssets
{
    // Per-pawn primary cues are mutually exclusive; the wall guide remains private.
    private static readonly Dictionary<(string Key, string State), string> Names = new()
    {
        [("primary", "ram")] = "ram",
        [("primary", "jet")] = "jet",
        [("primary", "drain")] = "drain",
        [("primary", "surge")] = "surge",
        [("primary", "shield")] = "shield",
        [("black_hole", "vortex")] = "vortex",
        [("quick_scrape", "up")] = "up",
        [("M18", "up")] = "up",
        [("toxic_smoke", "smoke")] = "smoke_dual",
        [("G03", "smoke")] = "smoke_heal",
        [("G10", "smoke")] = "smoke_heal",
        [("G04", "smoke")] = "smoke_toxic",
        [("root_bomb", "root")] = "root",
        [("death_insurance", "shield")] = "shield",
        [("H05", "shield")] = "shield",
        [("H14", "shield")] = "shield",
        [("E07", "shield")] = "shield",
        [("earth_wall", "preview")] = "preview",
    };

    internal static IEnumerable<string> All => Names.Values.Distinct();
    internal static string Path(string name) => $"particles/caoren/effects/{name}.vpcf";

    internal static string? Resolve(VisualEffect effect) =>
        Names.GetValueOrDefault((effect.Key, effect.State));

    internal static float? Lifetime(string asset) => asset == "up" ? .23f : null;

    internal static bool PublicObject(VisualEffect effect) =>
        effect is { Channel: VisualChannel.World, Audience: VisualAudience.Scene, Player: null,
            State: "smoke", Entity: > 0, Position: null, Key: "toxic_smoke" or "G03" or "G04" or "G10" };
}
