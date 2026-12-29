using System.Globalization;
using System.Text.RegularExpressions;
using CaorenCup.Contracts;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Commands;

namespace CS2_SimpleAdmin;

internal static class PenaltyDuration
{
    private static readonly Dictionary<string, int> MinutesPerUnit = new()
    {
        ["m"] = 1, ["h"] = 60, ["d"] = 1440, ["w"] = 10080, ["mo"] = 43200, ["y"] = 525600
    };

    internal static bool TryGetUnit(string unit, out int minutes) => MinutesPerUnit.TryGetValue(unit, out minutes);

    // Missing arguments keep the command's menu/default behavior. Invalid input must never mean permanent.
    public static bool TryRead(CCSPlayerController? caller, CommandInfo command, out int minutes, int omitted = -1)
    {
        if (command.ArgCount <= 2)
        {
            minutes = omitted;
            return true;
        }

        if (TryParse(command.GetArg(2), out minutes)) return true;
        CaorenCupChat.Reply(caller, "处罚时长无效，请输入分钟数或 1h30m 这样的时长；永久请输入 0。");
        return false;
    }

    internal static bool TryParse(string input, out int minutes)
    {
        var text = input.Trim().ToLowerInvariant();
        if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out minutes)) return true;

        int position = 0;
        long total = 0;
        foreach (Match part in Regex.Matches(text, @"\G([0-9]+)([a-z]+)\s*"))
        {
            if (!int.TryParse(part.Groups[1].Value, out var value) ||
                !TryGetUnit(part.Groups[2].Value, out var factor)) return false;

            total += (long)value * factor;
            if (total > int.MaxValue) return false;
            position += part.Length;
        }

        if (position != text.Length || total == 0) return false;
        minutes = (int)total;
        return true;
    }
}
