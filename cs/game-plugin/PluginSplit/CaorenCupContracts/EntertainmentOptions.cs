using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Contracts;

public interface IEntertainmentOptions
{
    GameModeResult ValidateOverrides(IReadOnlyDictionary<string, string> values);
    IReadOnlyDictionary<string, string> OwnerDefaults() => new Dictionary<string, string>();
}

public sealed record EntertainmentSnapshot(string Instance, long Revision,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Modes)
{
    public string[] RecoveryModes { get; init; } = [];
}

public interface ISharedEntertainmentSettings
{
    EntertainmentSnapshot ReadEntertainment();
    GameModeResult SelectForRecovery(string modeId);
    GameModeResult ResetEntertainment(string modeId);
}

public static class EntertainmentNotice
{
    public static void Global(string text)
    {
        var message = CaorenCupChat.StripChatColors(text);
        CaorenCupChat.Send(message, CaorenCupChatAudience.Global, line =>
            Server.PrintToChatAll(line.Replace(ChatColors.Default, ChatColors.Red)));
        Console.WriteLine(CaorenCupChat.FormatConsoleMessage(message));
    }

    public static string Setting(string name, string value)
    {
        string Pool(string label, int count) => label + " " + (value switch
        {
            "all" => count, "none" => 0, _ => value.Count(ch => ch == '.') + 1
        }) + "/" + count;
        return name switch
        {
            "css_random_cards" => Pool("强化池", 71),
            "css_chaos_games" => Pool("玩法池", 42),
            "css_chaos_mods" => Pool("小修改", 56),
            "css_random_income" => $"每轮 {value} 券",
            "css_random_cap" => $"表现上限 {value} 券",
            "css_random_buys" => $"限购 {value} 次",
            "css_random_free" => $"免费刷新 {value} 次",
            "css_random_exchanges" => $"换券 {value} 次",
            "css_random_upgrade" => value == "0" ? "关闭定向升级" : $"每 {value} 轮定向升级",
            "css_random_freeze" => $"冻结 {value} 秒",
            "css_random_extra" => $"升级额外 {value} 秒",
            "css_chaos_weights" => "五档概率 " + value.Replace('.', '/'),
            "css_chaos_recent" => value is "true" or "1" ? "近期避重" : "关闭近期避重",
            "css_chaos_interval" => $"每 {value} 轮换组",
            _ => $"{name} = {value}"
        };
    }
}
