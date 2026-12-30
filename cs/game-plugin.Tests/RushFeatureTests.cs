using CaotaiCup.Contracts;
using CaotaiCup.Gamemodes.Rush;
using Xunit;

namespace CaotaiCup.GamePlugin.Tests;

public sealed class RushFeatureTests
{
    [Fact]
    public void Start_commands_reset_gameplay_and_switch_to_rush()
    {
        Assert.Equal(
            new[]
            {
                "css_reset_plu",
                "game_type 0",
                "game_mode 6",
                "changelevel rush_001",
            },
            RushModePlan.StartCommands);
    }

    [Fact]
    public void New_match_restores_official_round_limit_after_early_castle_win()
    {
        Assert.Equal(new[] { "mp_maxrounds 15" }, RushModePlan.NewMatchCommands);
    }

    [Fact]
    public void Begin_new_match_accepts_only_live_or_the_synchronous_warmup_end_window()
    {
        var provider = new RushGameModeProvider();
        var state = new ActiveGameModeState("rush", GameModeLifecycleState.Warmup, 20, 1);
        bool fail = true;
        var context = new GameModeRuntimeContext
        {
            GetCurrentMap = () => "rush_001",
            Notify = _ => { },
            ModePreset = new Dictionary<string, string> { ["mp_maxrounds"] = "18" },
            ExecuteServerCommand = command =>
            {
                if (command != "mp_warmup_end") return;
                Assert.Equal("mp_maxrounds 18", provider.NewMatchCommand(state));
                Assert.Null(provider.NewMatchCommand(state with { ModeId = "competitive" }));
                if (fail) throw new InvalidOperationException();
            }
        };
        provider.OnWarmupStarted(context);
        Assert.Null(provider.NewMatchCommand(state));
        Assert.Throws<InvalidOperationException>(() => provider.OnLiveStarted(context));
        Assert.Null(provider.NewMatchCommand(state));
        fail = false;
        Assert.True(provider.OnLiveStarted(context).Success);
        Assert.Null(provider.NewMatchCommand(state));
        var live = state with
        {
            Lifecycle = GameModeLifecycleState.Live,
            CvarOverrides = new Dictionary<string, string> { ["mp_maxrounds"] = "27" }
        };
        Assert.Equal("mp_maxrounds 27", provider.NewMatchCommand(live));
        Assert.Equal("mp_maxrounds 27", provider.NewMatchCommand(live));
        Assert.Null(provider.NewMatchCommand(live with { Lifecycle = GameModeLifecycleState.Stopped }));
    }

    [Theory]
    [InlineData("rush_001")]
    [InlineData("RUSH_001")]
    [InlineData(" rush_001 ")]
    public void Official_rush_map_is_recognized(string mapName)
    {
        Assert.True(RushModePlan.IsRushMap(mapName));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("de_ancient")]
    [InlineData("aim_rush")]
    public void Other_maps_are_not_recognized_as_official_rush(string? mapName)
    {
        Assert.False(RushModePlan.IsRushMap(mapName));
    }
}
