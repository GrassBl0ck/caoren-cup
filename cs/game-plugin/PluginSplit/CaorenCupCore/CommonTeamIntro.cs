using CounterStrikeSharp.API;
using CaorenCup.Features;

namespace CaorenCup.Core;

internal static class CommonTeamIntro
{
    internal static string ConfigPath => Path.Combine(Server.GameDirectory, "csgo", "cfg", "grass", "default_common.cfg");
    internal static bool IsSetting(string name) => name is "mp_team_intro_type" or "mp_team_intro_time";

    // Only replay the two presentation keys on map load and in modes that own their
    // warmup. Executing the full common cfg here would overwrite their gameplay settings.
    internal static IEnumerable<(string Name, string Value)> FromConfig(IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            var parts = line.Split("//", 2)[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && IsSetting(parts[0]))
                yield return (parts[0], parts[1].Trim('"'));
        }
    }

    internal static void Apply()
    {
        if (!File.Exists(ConfigPath)) return;
        foreach (var (name, value) in FromConfig(File.ReadLines(ConfigPath)))
            if (ManagedCvarScope.FindVariable(name) is { } variable && variable.ValueAsString != value)
                variable.ValueAsString = value;
    }
}
