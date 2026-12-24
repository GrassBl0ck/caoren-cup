using System.Text.RegularExpressions;

namespace CaorenCupPlugin;

public static class GameModeCommandPolicy
{
    private static readonly HashSet<string> AllowedModes = new(StringComparer.OrdinalIgnoreCase)
    {
        "competitive",
        "random",
        "chaos",
        "infection",
        "rush",
        "ability",
        "undercover",
        "unbalanced",
    };

    private static readonly HashSet<string> AllowedCvars = new(StringComparer.OrdinalIgnoreCase)
    {
        "mp_freezetime",
        "mp_roundtime_defuse",
        "mp_round_restart_delay",
        "mp_maxrounds",
        "mp_halftime",
        "mp_warmuptime",
        "mp_warmup_pausetimer",
        "mp_startmoney",
        "mp_buytime",
        "mp_buy_anywhere",
        "mp_autoteambalance",
        "mp_limitteams",
    };

    private static readonly Regex SafeValue = new(@"\A[A-Za-z0-9_.-]+\z", RegexOptions.CultureInvariant);

    public static bool IsAllowedMode(string? modeId) => modeId is not null && AllowedModes.Contains(modeId);

    public static bool IsAllowedCvar(string name, string value)
    {
        if (value is not { Length: > 0 and <= 2048 } || !SafeValue.IsMatch(value)) return false;
        return name switch
        {
            "css_chaos_interval" or "css_random_buys" => InRange(value, 1, 5),
            "css_random_income" => InRange(value, 1, 20),
            "css_random_cap" or "css_random_exchanges" => InRange(value, 0, 10),
            "css_random_free" => InRange(value, 0, 5),
            "css_random_upgrade" => InRange(value, 0, 12),
            "css_random_freeze" => InRange(value, 15, 60),
            "css_random_extra" => InRange(value, 0, 30),
            "css_chaos_recent" => value is "1" or "0" or "true" or "false",
            "css_chaos_weights" => ValidWeights(value),
            "css_random_cards" or "css_chaos_games" or "css_chaos_mods" => ValidPool(name, value),
            _ => AllowedCvars.Contains(name),
        };
    }

    public static bool IsAllowedCvar(string? modeId, string name, string value)
    {
        if (name.StartsWith("css_random_", StringComparison.Ordinal)) return modeId == "random" && IsAllowedCvar(name, value);
        if (name.StartsWith("css_chaos_", StringComparison.Ordinal)) return modeId == "chaos" && IsAllowedCvar(name, value);
        return modeId is not ("random" or "chaos") && IsAllowedCvar(name, value);
    }

    private static bool InRange(string value, int min, int max) =>
        value.Length is >= 1 and <= 3 && (value.Length == 1 || value[0] != '0') && value.All(char.IsAsciiDigit)
        && int.TryParse(value, out var number) && number >= min && number <= max;

    private static bool ValidWeights(string value)
    {
        var parts = value.Split('.');
        return parts.Length == 5 && parts.All(x => InRange(x, 0, 100)) && parts.Sum(x => int.Parse(x)) == 100;
    }

    // Providers validate exact membership against their own enabled catalogs.
    private static bool ValidPool(string key, string value)
    {
        if (value == "all" || key == "css_chaos_mods" && value == "none") return true;
        var ids = value.Split('.');
        if (ids.Length != ids.Distinct(StringComparer.Ordinal).Count()) return false;
        if (key == "css_random_cards")
            return ids.Length is >= 3 and <= 71 && ids.All(id => id.Length > 0 && id is not ("all" or "none")
                && id.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_'));
        return ids.Length <= (key == "css_chaos_games" ? 42 : 56)
            && ids.All(id => id.Length == 3 && (key == "css_chaos_games" ? id[0] == 'F' : "MWGHET".Contains(id[0]))
                && char.IsAsciiDigit(id[1]) && char.IsAsciiDigit(id[2]) && id[1..] != "00"
                && (key != "css_chaos_games" || int.Parse(id[1..]) <= 42));
    }
}
