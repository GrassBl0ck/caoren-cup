using System.Globalization;
using CaorenCup.Contracts;

namespace CaorenCup.Gamemodes.Chaos;

internal sealed record ChaosOptions(ChaosSettings Settings, int Interval)
{
    private static ChaosRules Rules => ChaosRules.Current;
    private int[] Weights => Settings.Weights ?? Rules.Presets["标准轮盘"];

    internal IReadOnlyDictionary<string, string> PanelValues() => new Dictionary<string, string>
    {
        ["css_chaos_interval"] = Interval.ToString(CultureInfo.InvariantCulture),
        ["css_chaos_weights"] = string.Join(".", Weights),
        ["css_chaos_recent"] = Settings.AvoidRecent ? "1" : "0",
        ["css_chaos_games"] = Settings.Games is null ? "all" : string.Join(".", Settings.Games),
        ["css_chaos_mods"] = Settings.Modifiers switch { null => "all", [] => "none", var ids => string.Join(".", ids) },
    };

    internal bool Custom => Interval != 1 || !Settings.AvoidRecent ||
        !Weights.SequenceEqual(Rules.Presets["标准轮盘"]) ||
        Settings.Games is { } games && games.Length != Rules.Games.Length ||
        Settings.Modifiers is { } mods && mods.Length != Rules.Modifiers.Length;

    internal string Summary()
    {
        var preset = Rules.Presets.FirstOrDefault(pair => Weights.SequenceEqual(pair.Value)).Key;
        return $"{preset ?? "自定义概率"}（{string.Join("/", Weights)}），每 {Interval} 回合轮换，" +
            $"近期避重{(Settings.AvoidRecent ? "开启" : "关闭")}，" +
            $"完整玩法 {Settings.Games?.Length ?? Rules.Games.Length} 个，小修改 {Settings.Modifiers?.Length ?? Rules.Modifiers.Length} 条";
    }

    internal static ChaosOptions Parse(ChaosSettings local, IReadOnlyDictionary<string, string> values)
    {
        var settings = local;
        int interval = 1;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in values)
        {
            if (!seen.Add(name) || string.IsNullOrEmpty(value) || value.Length > 2048 ||
                value.Any(c => c != '.' && !char.IsAsciiLetterOrDigit(c)))
                throw new InvalidDataException("轮盘参数重复、过长或含有非法字符。");
            switch (name.ToLowerInvariant())
            {
                case "css_chaos_interval":
                    interval = Number(value);
                    if (interval is < 1 or > 5) throw new InvalidDataException("轮换间隔须为 1 至 5 回合。");
                    break;
                case "css_chaos_weights":
                    settings = settings with { Weights = value.Split('.').Select(Number).ToArray() };
                    break;
                case "css_chaos_recent":
                    settings = settings with { AvoidRecent = value switch
                    {
                        "0" or "false" => false,
                        "1" or "true" => true,
                        _ => throw new InvalidDataException("近期避重须为 0、1、true 或 false。")
                    } };
                    break;
                case "css_chaos_games":
                    settings = settings with { Games = value == "all" ? null : value.Split('.') };
                    break;
                case "css_chaos_mods":
                    settings = settings with { Modifiers = value switch
                    {
                        "all" => null,
                        "none" => [],
                        _ => value.Split('.')
                    } };
                    break;
                default:
                    throw new InvalidDataException("不支持该轮盘设置。");
            }
        }
        Validate(settings);
        return new(settings, interval);
    }

    private static int Number(string value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var result)
            ? result : throw new InvalidDataException("轮盘间隔和概率仅接受非负整数。");

    internal static void Validate(ChaosSettings settings)
    {
        static bool Valid(string[]? pool, IEnumerable<string> keys) => pool == null ||
            pool.Distinct().Count() == pool.Length && !pool.Except(keys).Any();
        if (settings.Games is { Length: 0 } || !Valid(settings.Games, Rules.Games.Select(game => game.Id)))
            throw new InvalidDataException("完整玩法池为空，或存在重复、未知的编号。");
        if (!Valid(settings.Modifiers, Rules.Modifiers.Select(item => item.Id)))
            throw new InvalidDataException("小修改池中存在重复、未知的编号。");
        if (settings.Weights is { } weights &&
            (weights.Length != 5 || weights.Any(x => x < 0 || x > 100) || weights.Sum() != 100))
            throw new InvalidDataException("轮盘五档概率须合计 100%。");
    }
}

public sealed partial class ChaosPlugin : IEntertainmentOptions
{
    public IReadOnlyDictionary<string, string> OwnerDefaults() =>
        ChaosOptions.Parse(ChaosSettings.Read(ModuleDirectory), new Dictionary<string, string>()).PanelValues();

    public GameModeResult ValidateOverrides(IReadOnlyDictionary<string, string> values)
    {
        try
        {
            var options = ChaosOptions.Parse(ChaosSettings.Read(ModuleDirectory), values);
            return GameModeResult.Ok(options.Summary());
        }
        catch (Exception error) { return GameModeResult.Fail($"轮盘配置无效：{error.Message}"); }
    }
}
