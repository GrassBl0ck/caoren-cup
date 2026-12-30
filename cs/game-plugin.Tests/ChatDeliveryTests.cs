using CaotaiCup.Contracts;
using CounterStrikeSharp.API.Modules.Utils;
using System.Text;
using Xunit;

namespace CaotaiCup.GamePlugin.Tests;

public sealed class ChatDeliveryTests
{
    [Theory]
    [InlineData(CaotaiCupChatAudience.Private)]
    [InlineData(CaotaiCupChatAudience.Group)]
    [InlineData(CaotaiCupChatAudience.Global)]
    public void Actual_delivery_keeps_the_selected_audience_and_one_prefix(CaotaiCupChatAudience audience)
    {
        var received = new List<(string Recipient, string Text)>();
        CaotaiCupChat.SendToRecipients(new[] { "目标", "队友", "目标" }, "[草人杯] 第一行\n第二行", audience,
            (recipient, text) => received.Add((recipient, text)));

        Assert.Equal(4, received.Count);
        Assert.Equal(new[] { "目标", "队友" }, received.Select(item => item.Recipient).Distinct());
        var color = audience switch
        {
            CaotaiCupChatAudience.Private => ChatColors.Green,
            CaotaiCupChatAudience.Group => ChatColors.Yellow,
            _ => ChatColors.Red,
        };
        Assert.All(received, item =>
        {
            Assert.StartsWith($" {color}[草台杯]{ChatColors.Default} ", item.Text);
            Assert.Equal(1, item.Text.Split("[草台杯]").Length - 1);
            Assert.DoesNotContain('\n', item.Text);
        });
        Assert.DoesNotContain(received, item => item.Recipient == "敌方");
    }

    [Fact]
    public void Long_unicode_messages_are_delivered_without_loss_or_broken_runes()
    {
        var content = string.Concat(Enumerable.Repeat("头部缩放😀", 90));
        var delivered = new List<string>();
        CaotaiCupChat.Send(content, CaotaiCupChatAudience.Global, delivered.Add);
        Assert.True(delivered.Count > 1);
        var prefix = CaotaiCupChat.FormatGlobalMessage(string.Empty);
        Assert.All(delivered, line =>
        {
            Assert.InRange(Encoding.UTF8.GetByteCount(line), 1, CaotaiCupChat.MaxChatBytes);
            Assert.DoesNotContain('�', line);
            Assert.StartsWith(prefix, line);
        });
        Assert.Equal(content, string.Concat(delivered.Select(line => line[prefix.Length..])));
    }

    [Fact]
    public void Empty_groups_and_blank_lines_do_not_send_messages()
    {
        var delivered = new List<string>();
        CaotaiCupChat.SendToRecipients(Array.Empty<int>(), "秘密任务", CaotaiCupChatAudience.Group, (_, line) => delivered.Add(line));
        CaotaiCupChat.Send(" \r\n ", CaotaiCupChatAudience.Global, delivered.Add);
        Assert.Empty(delivered);
    }

    [Fact]
    public void Console_output_has_one_plain_prefix_and_no_chat_color_controls()
    {
        var result = CaotaiCupChat.FormatConsoleMessage($"{ChatColors.Red}[草人杯][草人杯] 已恢复{ChatColors.Default}");
        Assert.Equal("[草台杯] 已恢复", result);
    }
}
