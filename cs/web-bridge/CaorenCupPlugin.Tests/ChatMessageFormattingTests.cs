using BridgePlugin = CaorenCupPlugin.CaorenCupPlugin;
using CounterStrikeSharp.API.Modules.Utils;
using Xunit;

namespace CaorenCupPlugin.Tests;

public sealed class ChatMessageFormattingTests
{
    [Theory]
    [InlineData(1, "", "login")]
    [InlineData(2, "bind", "bind")]
    [InlineData(2, "BIND", "bind")]
    [InlineData(2, "other", null)]
    [InlineData(3, "bind", null)]
    public void Game_code_commands_have_distinct_purposes(int count, string argument, string? purpose)
        => Assert.Equal(purpose, BridgePlugin.GameCodePurpose(count, argument));

    [Fact]
    public void Private_message_keeps_a_single_green_leading_tag()
    {
        string message = BridgePlugin.FormatPrivateChatMessage("[草人杯] [草人杯] 正在生成登录码");

        Assert.StartsWith($" {ChatColors.Green}[草台杯]{ChatColors.Default} ", message);
        Assert.Equal(1, message.Split("[草台杯]").Length - 1);
        Assert.EndsWith("正在生成登录码", message);
    }

    [Fact]
    public void Global_message_uses_red_tag()
    {
        string message = BridgePlugin.FormatGlobalChatMessage("[草人杯] 全员公告");

        Assert.StartsWith($" {ChatColors.Red}[草台杯]{ChatColors.Default} ", message);
        Assert.Equal(1, message.Split("[草台杯]").Length - 1);
    }
}
