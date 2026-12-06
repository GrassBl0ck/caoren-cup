using CaorenCup.Core;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class GameModeKeyRoutingTests
{
    [Theory]
    [InlineData("random", "css_rbcast 2")]
    [InlineData("deathmatch", null)]
    [InlineData("warmup", null)]
    [InlineData(null, null)]
    public void Shared_key_routes_only_to_a_known_action_for_the_running_mode(string? mode, string? expected) =>
        Assert.Equal(expected, GameModeKeyRouting.Resolve(mode, ["deathmatch-guns", "rb-2", "css_say", "menu"]));

    [Theory]
    [InlineData("ultimate", "ability", "css_ult")]
    [InlineData("buffs", "random", "css_randombuffs")]
    [InlineData("rb-1", "random", "css_rbcast 1")]
    [InlineData("rb-2", "random", "css_rbcast 2")]
    [InlineData("rb-3", "random", "css_rbcast 3")]
    [InlineData("chaos-info", "chaos", "css_chaosinfo")]
    [InlineData("duel-guns", "duel", "css_guns")]
    [InlineData("unbalanced-sp", "unbalanced", "css_sp")]
    public void A_single_mode_action_is_ignored_outside_its_own_mode(string action, string mode, string command)
    {
        Assert.Equal(command, GameModeKeyRouting.Resolve(mode, [action]));
        Assert.Null(GameModeKeyRouting.Resolve("competitive", [action]));
        Assert.Null(GameModeKeyRouting.Resolve("warmup", [action]));
        Assert.Null(GameModeKeyRouting.Resolve(null, [action]));
    }
}
