using CaorenCup.Contracts;
using Xunit;

namespace CaorenCupPlugin.Tests;

public class GameModeBridgePolicyTests
{
    [Fact]
    public void HeartbeatSerializesLifecycleAsWebProtocolString()
    {
        var state = new ActiveGameModeState("random", GameModeLifecycleState.Live, 15, 4);
        var json = System.Text.Json.JsonSerializer.Serialize(GameModeBridgePolicy.ToHeartbeatState(state), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        Assert.Contains("\"lifecycle\":\"Live\"", json);
    }
    [Fact]
    public void MissingOrRejectedProviderNeverStartsPreviousMode()
    {
        var runtime = new FakeRuntime();
        Assert.False(GameModeBridgePolicy.Apply(runtime, "GAME_MODE_START", "random", new Dictionary<string, string>()).Success);
        Assert.Equal(0, runtime.Starts);
        runtime.Loaded = true;
        runtime.RejectSelection = true;
        Assert.False(GameModeBridgePolicy.Apply(runtime, "GAME_MODE_START", "random", new Dictionary<string, string>()).Success);
        Assert.Equal(0, runtime.Starts);
    }

    [Fact]
    public void FixedRandomRulesCannotBeOverriddenAndValidStartForwardsWarmup()
    {
        var runtime = new FakeRuntime { Loaded = true };
        Assert.False(GameModeBridgePolicy.Apply(runtime, "GAME_MODE_START", "random", new Dictionary<string, string> { ["mp_maxrounds"] = "13" }).Success);
        Assert.Equal(0, runtime.Selections);
        Assert.True(GameModeBridgePolicy.Apply(runtime, "GAME_MODE_START", "random", new Dictionary<string, string>(), 20, "de_dust2").Success);
        Assert.Equal(1, runtime.Starts);
        Assert.Equal(20, runtime.Warmup);
        Assert.Equal("de_dust2", runtime.Map);
    }

    [Fact]
    public void RandomRejectsOlderModeOrRevisionHeartbeat()
    {
        var current = new ActiveGameModeState("random", GameModeLifecycleState.Live, 15, 4);
        Assert.False(GameModeBridgePolicy.MatchesRandomHeartbeat(new() { GameModeId = "competitive", GameModeRevision = 4 }, current));
        Assert.False(GameModeBridgePolicy.MatchesRandomHeartbeat(new() { GameModeId = "random", GameModeRevision = 3 }, current));
        Assert.False(GameModeBridgePolicy.MatchesRandomHeartbeat(new(), current));
        Assert.True(GameModeBridgePolicy.MatchesRandomHeartbeat(new() { GameModeId = "random", GameModeRevision = 4 }, current));
        Assert.True(GameModeBridgePolicy.MatchesRandomHeartbeat(new(), new("competitive", GameModeLifecycleState.Live, 15, 4)));
    }

    [Theory]
    [InlineData("GAME_MODE_SELECT")]
    [InlineData("GAME_MODE_START")]
    [InlineData("GAME_MODE_STOP")]
    public void Legacy_duel_mode_requests_never_mutate_even_a_loaded_runtime(string type)
    {
        var runtime = new FakeRuntime { Loaded = true };
        var before = runtime.State;
        var result = GameModeBridgePolicy.Apply(runtime, type, "duel",
            new Dictionary<string, string> { ["mp_freezetime"] = "4" });

        Assert.False(result.Success);
        Assert.Equal(before, runtime.State);
        Assert.Equal((0, 0, 0, 0), (runtime.Selections, runtime.Starts, runtime.Overrides, runtime.Stops));
    }

    [Fact]
    public void Idle_local_selection_is_not_sent_to_web_and_cannot_be_stopped_by_an_untargeted_request()
    {
        var runtime = new FakeRuntime { SelectedMode = "duel" };
        Assert.Null(GameModeBridgePolicy.ToHeartbeatState(runtime.State));
        Assert.False(GameModeBridgePolicy.Apply(runtime, "GAME_MODE_STOP", "", new Dictionary<string, string>()).Success);
        Assert.Equal(0, runtime.Stops);

        runtime.SelectedMode = "random";
        Assert.True(GameModeBridgePolicy.Apply(runtime, "GAME_MODE_STOP", "", new Dictionary<string, string>()).Success);
        Assert.Equal(1, runtime.Stops);
    }

    private sealed class FakeRuntime : ICaorenCupGameModeRuntime
    {
        public bool Loaded, RejectSelection;
        public int Starts, Selections, Overrides, Stops;
        public string SelectedMode = "competitive";
        public int? Warmup;
        public string? Map;
        public ActiveGameModeState State => new(SelectedMode, GameModeLifecycleState.Lobby, 15, 1);
        public IReadOnlyList<GameModeDescriptor> AvailableModes => Loaded ? [
            new("duel", "Duel", "Duel", [], null, 15, [new("mp_freezetime", GameModeCvarType.Integer, "3")]),
            new("random", "随机乱斗", "Random", [], null, 15,
            [new("mp_maxrounds", GameModeCvarType.Integer, "24", "24", "24", WebEditable: false, GameEditable: false)])] : [];
        public GameModeResult SelectMode(string modeId) { Selections++; return RejectSelection ? GameModeResult.Fail("blocked") : GameModeResult.Ok("selected"); }
        public GameModeResult SetOverride(string name, string value, bool webSource) { Overrides++; return GameModeResult.Ok("set"); }
        public GameModeResult Start(string? mapName = null, int? warmupSeconds = null) { Starts++; Map = mapName; Warmup = warmupSeconds; return GameModeResult.Ok("started"); }
        public GameModeResult Stop() { Stops++; return GameModeResult.Ok("stopped"); }
        public string GetStatusText() => "test";
    }
}
