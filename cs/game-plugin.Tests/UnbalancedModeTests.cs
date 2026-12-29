using CaorenCup.Contracts;
using CaorenCup.Gamemodes.Unbalanced;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public class UnbalancedModeTests
{
    [Fact]
    public void Individual_purchases_use_team_size_and_reset_each_round()
    {
        Assert.Equal(1200, SkillPoints.PointPrice(3, 5));
        Assert.Equal(1200, SkillPoints.PointPrice(4, 4));
        Assert.Equal(1600, SkillPoints.PointPrice(5, 3));
        var points = new SkillPoints();
        points.EnterMode();
        int cash = 5000;
        Assert.False(points.TryPurchase(1, 1200, 1199, _ => Assert.Fail()));
        Assert.True(points.TryPurchase(1, 1200, cash, x => cash = x));
        Assert.True(points.TryPurchase(1, 1200, cash, x => cash = x));
        Assert.False(points.TryPurchase(1, 1200, cash, _ => Assert.Fail()));
        points.SetEnabled(false);
        points.SetEnabled(true);
        Assert.False(points.TryPurchase(1, 1200, cash, _ => Assert.Fail()));
        Assert.Equal(2600, cash);
        Assert.True(points.TryPurchase(2, 1200, 1200, x => Assert.Equal(0, x)));
        points.BeginLive();
        Assert.True(points.TryPurchase(1, 1200, cash, x => cash = x));
    }

    [Theory]
    [InlineData("1", true)]
    [InlineData("3", true)]
    [InlineData("5", true)]
    [InlineData("r", true)]
    [InlineData("rand", true)]
    [InlineData("buy", true)]
    [InlineData("on", false)]
    [InlineData("off", false)]
    [InlineData("swap", false)]
    [InlineData("ct", false)]
    public void Chat_spending_does_not_repurpose_console_or_admin_commands(string action, bool playerAction)
    {
        Assert.Equal(playerAction, SkillPoints.IsPlayerAction(true, action));
        Assert.False(SkillPoints.IsPlayerAction(false, action));
    }

    [Theory]
    [InlineData(" -1 ", -1, true)]
    [InlineData(" +3 ", 3, true)]
    [InlineData(" 3 ", 3, false)]
    public void Point_adjustment_uses_the_same_token_for_sign_and_value(string input, int expected, bool relative)
    {
        Assert.True(SkillPoints.TryParseAdjustment(input, out int value, out bool isRelative));
        Assert.Equal(expected, value);
        Assert.Equal(relative, isRelative);
    }

    [Fact]
    public void Selecting_is_inert_and_skill_points_follow_match_lifetime()
    {
        var changes = new List<string>();
        var commands = new List<string>();
        var provider = new UnbalancedModeProvider(() => changes.Add("warmup"), () => changes.Add("live"), () => changes.Add("stop"));
        var context = new GameModeRuntimeContext
        {
            GetCurrentMap = () => "de_mirage", ExecuteServerCommand = commands.Add, Notify = _ => {}
        };
        Assert.Equal("default_unbalanced.cfg", provider.Descriptor.ConfigFileName);
        Assert.True(provider.ValidateStart(new("unbalanced", "de_mirage", 15, new Dictionary<string,string>()), context).Success);
        Assert.Empty(changes);
        Assert.True(provider.OnWarmupStarted(context).Success);
        Assert.True(provider.OnLiveStarted(context).Success);
        Assert.Equal(["warmup", "live"], changes);
        Assert.Equal(["mp_warmup_end"], commands);
        Assert.True(provider.OnStopped(context).Success);
        Assert.Equal(["warmup", "live", "stop"], changes);
        Assert.True(provider.OnWarmupStarted(context).Success);
        Assert.Equal(["warmup", "live", "stop", "warmup"], changes);
    }
}
