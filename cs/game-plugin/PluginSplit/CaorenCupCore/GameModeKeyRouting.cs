namespace CaorenCup.Core;

internal static class GameModeKeyRouting
{
    private static readonly Dictionary<string, (string Mode, string Command)> Routes = new(StringComparer.Ordinal)
    {
        ["ultimate"] = ("ability", "css_ult"),
        ["buffs"] = ("random", "css_randombuffs"),
        ["rb-1"] = ("random", "css_rbcast 1"),
        ["rb-2"] = ("random", "css_rbcast 2"),
        ["rb-3"] = ("random", "css_rbcast 3"),
        ["chaos-info"] = ("chaos", "css_chaosinfo"),
        ["duel-guns"] = ("duel", "css_guns"),
        ["unbalanced-sp"] = ("unbalanced", "css_sp")
    };

    internal static string? Resolve(string? currentMode, IEnumerable<string> candidates)
    {
        foreach (var key in candidates)
            if (Routes.TryGetValue(key, out var route) && route.Mode == currentMode) return route.Command;
        return null;
    }
}
