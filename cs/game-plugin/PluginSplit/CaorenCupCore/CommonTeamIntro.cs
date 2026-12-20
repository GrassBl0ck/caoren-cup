using CounterStrikeSharp.API;

namespace CaorenCup.Core;

internal static class CommonTeamIntro
{
    internal static string ConfigPath => Path.Combine(Server.GameDirectory, "csgo", "cfg", "grass", "default_common.cfg");
    internal static bool IsSetting(string name) => name is "mp_team_intro_type" or "mp_team_intro_time";

    internal static IEnumerable<(string Name, string Value)> FromConfig(IEnumerable<string> lines)
    {
        foreach (var line in lines)
        {
            var parts = line.Split("//", 2)[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && IsSetting(parts[0]))
                yield return (parts[0], parts[1].Trim('"'));
        }
    }
}
