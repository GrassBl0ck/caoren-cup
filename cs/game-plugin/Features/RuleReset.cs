using CaotaiCup.Contracts;
using CounterStrikeSharp.API.Core;

namespace CaotaiCup.Features;

internal static class RuleReset
{
    internal static bool Try(CCSPlayerController? player, string command, Action reset)
    {
        try
        {
            reset();
            return true;
        }
        catch (Exception error)
        {
            CaotaiCupChat.PrintToConsole($"{command} 恢复失败：{error.Message}");
            CaotaiCupChat.Reply(player, $"规则未完全恢复，请重试 {command} reset。");
            return false;
        }
    }
}
