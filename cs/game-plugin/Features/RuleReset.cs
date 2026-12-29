using CaorenCup.Contracts;
using CounterStrikeSharp.API.Core;

namespace CaorenCup.Features;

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
            CaorenCupChat.PrintToConsole($"{command} 恢复失败：{error.Message}");
            CaorenCupChat.Reply(player, $"规则未完全恢复，请重试 {command} reset。");
            return false;
        }
    }
}
