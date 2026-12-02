using CaorenCup.Contracts;
using CaorenCup.Gamemodes.Unbalanced;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public class UnbalancedModeTests
{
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
