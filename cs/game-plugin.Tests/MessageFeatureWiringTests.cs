using System.Runtime.CompilerServices;
using Xunit;

namespace CaotaiCup.GamePlugin.Tests;

// 原生宿主不可在单元测试中启动。这里只补充校验实际功能接入；传输和模式流程另有执行测试。
public sealed class MessageFeatureWiringTests
{
    private static string Source(string path, [CallerFilePath] string test = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(test)!, "../game-plugin", path)));

    [Theory]
    [InlineData("Features/FriendsVineFeature.cs", "CaotaiCupUtils.PrintToChatAll(FormattableString.Invariant(")]
    [InlineData("Features/DoubleJumpFeature.cs", "_plugin.SaveConfig, CaotaiCupUtils.PrintToChatAll")]
    [InlineData("Features/HeadSizeFeature.cs", "if (result.Success) CaotaiCupUtils.PrintToChatAll(message)")]
    [InlineData("Features/MovementRulesFeature.cs", "Announce(\"已请求恢复 /move 修改前的规则。\")")]
    [InlineData("Features/LoadoutFeature.cs", "Announce(\"已请求恢复 /loadout 修改前的规则。\")")]
    [InlineData("Features/ModifierFeature.cs", "Announce(\"已请求恢复 /combat 修改前的规则。\")")]
    public void Management_changes_reach_the_public_sender(string path, string call) => Assert.Contains(call, Source(path));

    [Fact]
    public void Role_changes_keep_private_errors_and_public_success_with_display_names()
    {
        var source = Source("PluginSplit/CaotaiCupGamemode_Ability/CaotaiCupAbilityPlugin.cs");
        Assert.Contains("definition.Name : abilityId", source);
        Assert.Contains("CaotaiCupChat.PrintToChatAll($\"{target.PlayerName} 的异能职业已设为 {roleName}", source);
        Assert.Contains("if (removed) CaotaiCupChat.PrintToChatAll", source);
        Assert.Contains("if (count > 0) CaotaiCupChat.PrintToChatAll", source);
        Assert.Contains("将在下一回合开始时生效", source);
        Assert.Contains("Reply(player, $\"{target.PlayerName} 当前没有异能职业分配", source);
    }

    [Fact]
    public void Vote_result_is_one_broadcast_outside_the_recipient_loop()
    {
        var source = Source("PluginSplit/CaotaiCupInGameMenu/VotingFeature.cs");
        var start = source.IndexOf("private void ProcessVoteResult()", StringComparison.Ordinal);
        var end = source.IndexOf("private void RaiseVoteCompleted", start, StringComparison.Ordinal);
        var method = source[start..end];
        Assert.Equal(1, method.Split("CaotaiCupChat.PrintToChatAll(").Length - 1);
        Assert.DoesNotContain("Chat(player.SteamID", method);
        Assert.True(method.IndexOf("CaotaiCupChat.PrintToChatAll", StringComparison.Ordinal) > method.IndexOf("RenderVoteNotice(player, true);\n        }", StringComparison.Ordinal));
    }
}
