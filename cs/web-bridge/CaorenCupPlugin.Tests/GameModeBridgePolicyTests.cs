using CaorenCup.Contracts;
using CaorenCup.Core;
using CaorenCup.Features;
using CaorenCup.Contracts.MatchRuntime;
using Xunit;

namespace CaorenCupPlugin.Tests;

[Collection("Match authority")]
public class GameModeBridgePolicyTests
{
    private sealed class PanelMode : ICaorenCupGameModeProvider, IEntertainmentOptions
    {
        public GameModeDescriptor Descriptor { get; } = new("random", "随机乱斗", "test", [], null, 20,
            [new("css_random_income", GameModeCvarType.Integer, "4", "1", "20")]);
        public string? Income;
        public GameModeResult ValidateStart(GameModeStartRequest request, GameModeRuntimeContext context)
        {
            Income = request.Overrides["css_random_income"];
            return GameModeResult.Ok("");
        }
        public GameModeResult ValidateOverrides(IReadOnlyDictionary<string, string> values) => GameModeResult.Ok("");
        public GameModeResult OnWarmupStarted(GameModeRuntimeContext context) => GameModeResult.Ok("");
        public GameModeResult OnLiveStarted(GameModeRuntimeContext context) => GameModeResult.Ok("");
        public GameModeResult OnStopped(GameModeRuntimeContext context) => GameModeResult.Ok("");
    }

    [Fact]
    public void Only_explicit_current_writes_change_settings_and_unprepared_start_never_replays_old_room_values()
    {
        var mode = new PanelMode();
        var callbacks = new Queue<Action>();
        CaorenCupPracticeState.EnterSleep();
        CaorenCupGameModeRegistry.Register(mode);
        try
        {
            using var runtime = new GameModeRuntime(new ManagedCvarScope(), (_, callback) => callbacks.Enqueue(callback),
                _ => { }, () => "de_mirage", _ => { }) { LoadChaosBaseline = () => null };
            string? infection = null;
            GameModeResult Send(string type, string? income = null, string? version = null)
            {
                var values = new Dictionary<string, string>();
                if (income is not null) values["css_random_income"] = income;
                return GameModeBridgePolicy.Apply(runtime, "GAME_MODE_" + type, "random", values, ref infection, settingsVersion: version);
            }
            string Version() => $"{runtime.ReadEntertainment().Instance}:{runtime.State.Revision}";
            Assert.Equal("4", Send("SELECT", "1").Entertainment!.Modes["random"]["css_random_income"]);
            var old = Version();
            Assert.Equal("8", Send("CONFIGURE", "8", old).Entertainment!.Modes["random"]["css_random_income"]);
            Assert.False(Send("RESET", version: old).Success);
            Assert.False(Send("CONFIGURE", "10", old).Success);
            Assert.False(Send("RESET", "8", Version()).Success);
            Assert.Equal("4", Send("RESET", version: Version()).Entertainment!.Modes["random"]["css_random_income"]);
            Assert.True(runtime.SetOverride("css_random_income", "7", false).Success);
            Assert.True(runtime.Stop().Success);
            Assert.Null(runtime.State.ModeId);
            Assert.True(Send("START", "2").Success);
            callbacks.Dequeue()();
            Assert.Equal("7", mode.Income);
            Assert.False(Send("RESET", version: Version()).Success);
            Assert.True(runtime.Stop().Success);
        }
        finally { CaorenCupGameModeRegistry.Unregister(mode); }
    }

    [Fact]
    public async Task Recovery_and_edit_acknowledgements_wait_for_commit_and_reject_stale_requests()
    {
        var mode = new PanelMode();
        CaorenCupPracticeState.EnterSleep();
        CaorenCupGameModeRegistry.Register(mode);
        var directory = Directory.CreateTempSubdirectory("bridge-settings-");
        try
        {
            File.WriteAllText(Path.Combine(directory.FullName, "random.json"), "{");
            var queue = System.Threading.Channels.Channel.CreateUnbounded<Action>();
            using var runtime = new GameModeRuntime(new ManagedCvarScope(), (_, _) => { }, _ => { },
                () => "de_mirage", _ => { })
            {
                EntertainmentDirectory = directory.FullName,
                DispatchSettings = callback => queue.Writer.TryWrite(callback)
            };
            string? infection = null;
            GameModeResult Send(string type, string? version, string? value = null)
            {
                var patch = new Dictionary<string, string>();
                if (value != null) patch["css_random_income"] = value;
                return GameModeBridgePolicy.Apply(runtime, "GAME_MODE_" + type, "random", patch, ref infection,
                    settingsVersion: version);
            }
            string Version() => $"{runtime.ReadEntertainment().Instance}:{runtime.State.Revision}";
            Assert.Contains("random", Send("SELECT", null).Entertainment!.RecoveryModes);
            Assert.Equal("random", runtime.State.ModeId);
            Assert.False(Send("START", null).Success);
            var token = Version();
            Assert.False(Send("RESET", null).Success);
            Assert.False(Send("CONFIGURE", token, "7").Success);
            foreach (var operation in new[] { "RESET", "CONFIGURE" })
            {
                var edit = operation == "CONFIGURE";
                var request = Send(operation, token, edit ? "8" : null);
                Assert.True(request.Pending);
                var command = new PluginCommand();
                var ack = CaorenCupPlugin.CompleteModeCommandAsync(command, request);
                var commit = await queue.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
                Assert.False(ack.IsCompleted);
                Assert.Null(command.ModeResult);
                Assert.False(Send("START", null).Success);
                commit();
                Assert.True(await ack.WaitAsync(TimeSpan.FromSeconds(5)));
                Assert.True(command.ModeResult!.Success);
                Assert.Equal(edit ? "8" : "4", command.ModeResult.Entertainment!.Modes["random"]["css_random_income"]);
                Assert.False(Send("CONFIGURE", token, "2").Success);
                token = Version();
            }
        }
        finally
        {
            CaorenCupGameModeRegistry.Unregister(mode);
            directory.Delete(true);
        }
    }

    [Fact]
    public void Chaos_heartbeat_only_exposes_supported_round_intervals()
    {
        foreach (var value in new[] { "1", "2", "3", "4", "5" })
            Assert.True(GameModeCommandPolicy.IsAllowedCvar("css_chaos_interval", value));
        foreach (var value in new[] { "0", "6", "30", "true" })
            Assert.False(GameModeCommandPolicy.IsAllowedCvar("css_chaos_interval", value));
        foreach (var key in new[] { "css_chaos_exclusive", "css_chaos_count", "css_chaos_budget" })
            Assert.False(GameModeCommandPolicy.IsAllowedCvar(key, "1"));
    }

    [Theory]
    [InlineData("random", "css_random_cards", "extra_jump.quick_dash.ant", true)]
    [InlineData("random", "css_random_cards", "ant.ant.quick_dash", false)]
    [InlineData("random", "css_random_cards", "quick_dash.ant", false)]
    [InlineData("random", "css_random_freeze", "60", true)]
    [InlineData("random", "css_random_freeze", "61", false)]
    [InlineData("random", "css_random_income", "1\n", false)]
    [InlineData("random", "css_random_free", "0", true)]
    [InlineData("random", "mp_freezetime", "20", false)]
    [InlineData("random", "css_chaos_interval", "3", false)]
    [InlineData("chaos", "css_chaos_weights", "0.0.0.0.100", true)]
    [InlineData("chaos", "css_chaos_weights", "0.0.0.1.100", false)]
    [InlineData("chaos", "css_chaos_games", "F05.F32", true)]
    [InlineData("chaos", "css_chaos_games", "F43", false)]
    [InlineData("chaos", "css_chaos_mods", "none", true)]
    [InlineData("chaos", "css_chaos_mods", "M04;quit", false)]
    [InlineData("chaos", "css_chaos_mods", "F32", false)]
    [InlineData("chaos", "css_chaos_mods", "H01.H01", false)]
    [InlineData("chaos", "css_chaos_games", "none", false)]
    public void Entertainment_settings_are_scoped_and_bounded(string mode, string key, string value, bool valid)
        => Assert.Equal(valid, GameModeCommandPolicy.IsAllowedCvar(mode, key, value));

    [Fact]
    public void Invalid_or_late_entertainment_edits_do_not_reach_runtime()
    {
        var runtime = new FakeRuntime { Loaded = true, SelectedMode = "random" };
        var options = new Dictionary<string, string> { ["css_random_cards"] = new string('a', 2048) + ".ant.quick_dash" };
        Assert.False(GameModeBridgePolicy.Apply(runtime, "GAME_MODE_SELECT", "random", options).Success);
        options["css_random_cards"] = "extra_jump.ant.quick_dash";
        runtime.Lifecycle = GameModeLifecycleState.Warmup;
        Assert.False(GameModeBridgePolicy.Apply(runtime, "GAME_MODE_SELECT", "random", options).Success);
        Assert.Equal((0, 0), (runtime.Selections, runtime.Overrides));
        runtime.Lifecycle = GameModeLifecycleState.Lobby;
        Assert.True(GameModeBridgePolicy.Apply(runtime, "GAME_MODE_SELECT", "random", options).Success);
        Assert.Equal(1, runtime.Overrides);
    }

    [Theory]
    [InlineData("competitive")]
    [InlineData("rush")]
    [InlineData("duel")]
    public void A_mode_without_a_guide_still_reports_its_activity(string id)
    {
        Assert.False(CaorenCupFirstRoundGuideAccess.SupportsMode(id));
        var live = new ActiveGameModeState(id, GameModeLifecycleState.Live, 20, 1);
        Assert.Equal(new ServerActivityHeartbeat(id, "live"), GameModeBridgePolicy.ToServerActivity(live, null));
        Assert.Equal(new ServerActivityHeartbeat(id, "warmup"),
            GameModeBridgePolicy.ToServerActivity(null, null, id, MatchStage.Warmup));
    }

    [Fact]
    public void HeartbeatSerializesLifecycleAsWebProtocolString()
    {
        var state = new ActiveGameModeState("random", GameModeLifecycleState.Live, 15, 4);
        var json = System.Text.Json.JsonSerializer.Serialize(GameModeBridgePolicy.ToHeartbeatState(state), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        Assert.Contains("\"lifecycle\":\"Live\"", json);
    }
    [Fact]
    public void Waiting_activity_does_not_turn_a_staged_formal_choice_into_a_running_match()
    {
        var staged = new ActiveGameModeState("random", GameModeLifecycleState.Lobby, 15, 6);
        Assert.Equal(new ServerActivityHeartbeat("deathmatch", "waiting"),
            GameModeBridgePolicy.ToServerActivity(staged, "deathmatch"));
        Assert.Equal(new ServerActivityHeartbeat("warmup", "waiting"),
            GameModeBridgePolicy.ToServerActivity(null, "warmup"));
        Assert.False(GameModeBridgePolicy.CanPublishMatchTelemetry(localMatchActive: false, "deathmatch"));
        Assert.False(GameModeBridgePolicy.CanPublishMatchTelemetry(localMatchActive: false, "warmup"));
        Assert.False(GameModeBridgePolicy.CanPublishMatchTelemetry(localMatchActive: true, null));
        Assert.True(GameModeBridgePolicy.CanPublishMatchTelemetry(localMatchActive: false, null));

        var room = new PluginHeartbeatResponse { GameModeId = "random", GameModeRevision = 5 };
        Assert.True(GameModeBridgePolicy.MatchesProviderHeartbeat(room, staged, waitingActive: true));
        Assert.True(GameModeBridgePolicy.MatchesProviderHeartbeat(room, null, waitingActive: true));
        Assert.False(GameModeBridgePolicy.MatchesProviderHeartbeat(room, staged with { Lifecycle = GameModeLifecycleState.Live }, waitingActive: true));
    }

    [Fact]
    public void Bootstrap_and_engine_warmup_rounds_do_not_reach_formal_telemetry()
    {
        Assert.False(GameModeBridgePolicy.CanPublishMatchTelemetry(false, null, GameModeLifecycleState.Lobby));
        Assert.False(GameModeBridgePolicy.CanPublishMatchTelemetry(false, null, GameModeLifecycleState.Warmup));
        Assert.True(GameModeBridgePolicy.CanPublishMatchTelemetry(false, null, GameModeLifecycleState.Live));
        Assert.True(GameModeBridgePolicy.CanPublishMatchTelemetry(false, null, GameModeLifecycleState.Stopping));
        Assert.True(GameModeBridgePolicy.CanPublishMatchTelemetry(false, null, GameModeLifecycleState.Lobby, hostedMatchActive: true));
        Assert.False(GameModeBridgePolicy.CanPublishMatchTelemetry(false, "warmup", GameModeLifecycleState.Lobby));
    }

    [Fact]
    public void Visible_activity_tracks_owned_hosted_stages_and_does_not_enable_remote_duel_control()
    {
        Assert.Equal(new ServerActivityHeartbeat("competitive", "live"),
            GameModeBridgePolicy.ToServerActivity(null, null, "competitive", MatchStage.SecondHalf));
        Assert.Equal(new ServerActivityHeartbeat("competitive", "stopping"),
            GameModeBridgePolicy.ToServerActivity(null, null, "competitive", MatchStage.Completed));
        var duel = new ActiveGameModeState("duel", GameModeLifecycleState.Live, 3, 2);
        Assert.Equal(new ServerActivityHeartbeat("duel", "live"), GameModeBridgePolicy.ToServerActivity(duel, null));
        Assert.Null(GameModeBridgePolicy.ToHeartbeatState(duel));
        Assert.Null(GameModeBridgePolicy.ToServerActivity(duel with { Lifecycle = GameModeLifecycleState.Stopped }, null));
    }

    [Theory]
    [InlineData(MatchStage.Disabled, false)]
    [InlineData(MatchStage.Staging, false)]
    [InlineData(MatchStage.Warmup, true)]
    [InlineData(MatchStage.ReadyCheck, true)]
    [InlineData(MatchStage.GoingLive, true)]
    [InlineData(MatchStage.FirstHalf, true)]
    [InlineData(MatchStage.Halftime, true)]
    [InlineData(MatchStage.SecondHalf, true)]
    [InlineData(MatchStage.OvertimeHalftime, true)]
    [InlineData(MatchStage.Overtime, true)]
    [InlineData(MatchStage.Recovering, true)]
    [InlineData(MatchStage.Completed, false)]
    [InlineData(MatchStage.Aborted, false)]
    public void Hosted_mode_actions_are_only_visible_between_warmup_and_match_end(MatchStage stage, bool expected) =>
        Assert.Equal(expected, GameModeBridgePolicy.HasPlayableHostedMode(stage));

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
        Assert.False(GameModeBridgePolicy.MatchesProviderHeartbeat(new() { GameModeId = "competitive", GameModeRevision = 4 }, current));
        Assert.False(GameModeBridgePolicy.MatchesProviderHeartbeat(new() { GameModeId = "random", GameModeRevision = 3 }, current));
        Assert.False(GameModeBridgePolicy.MatchesProviderHeartbeat(new(), current));
        Assert.True(GameModeBridgePolicy.MatchesProviderHeartbeat(new() { GameModeId = "random", GameModeRevision = 4 }, current));
        Assert.True(GameModeBridgePolicy.MatchesProviderHeartbeat(new(), new("competitive", GameModeLifecycleState.Live, 15, 4)));
    }

    [Fact]
    public void Infection_uses_the_current_supported_map_and_rejects_missing_provider_or_map_mismatch()
    {
        var runtime = new FakeRuntime();
        var none = new Dictionary<string, string>();
        Assert.False(GameModeBridgePolicy.Apply(runtime, "GAME_MODE_START", "infection", none, currentMap: "de_dust2").Success);
        runtime.Loaded = true;
        var descriptor = Assert.Single(runtime.AvailableModes, mode => mode.Id == "infection");
        Assert.False(GameModeBridgePolicy.IsAdvertised(descriptor with { Available = false }, "de_dust2"));
        Assert.False(GameModeBridgePolicy.IsAdvertised(descriptor, null));
        Assert.True(GameModeBridgePolicy.IsAdvertised(descriptor, "de_mirage"));
        Assert.True(GameModeBridgePolicy.IsAdvertised(descriptor, "de_dust2"));
        Assert.False(GameModeBridgePolicy.Apply(runtime, "GAME_MODE_SELECT", "infection", none, currentMap: "de_unknown").Success);
        Assert.False(GameModeBridgePolicy.Apply(runtime, "GAME_MODE_START", "infection", none, mapName: "de_mirage", currentMap: "de_dust2").Success);
        Assert.False(GameModeBridgePolicy.Apply(runtime, "GAME_MODE_START", "infection", new Dictionary<string, string> { ["mp_roundtime_defuse"] = "1" }, currentMap: "de_dust2").Success);
        Assert.Equal(0, runtime.Selections);
        Assert.Equal(0, runtime.Starts);
        Assert.True(GameModeBridgePolicy.Apply(runtime, "GAME_MODE_START", "infection", none, 15, "de_dust2", "de_dust2").Success);
        Assert.Equal(1, runtime.Starts);
        Assert.Equal("de_dust2", runtime.Map);
        Assert.True(GameModeBridgePolicy.Apply(runtime, "GAME_MODE_START", "infection", none, currentMap: "de_mirage").Success);
        Assert.Equal("de_mirage", runtime.Map);
    }

    [Fact]
    public void Infection_runtime_uses_the_heartbeat_revision_but_not_formal_match_statistics()
    {
        var active = new ActiveGameModeState("infection", GameModeLifecycleState.Live, 15, 11);
        Assert.NotNull(GameModeBridgePolicy.ToHeartbeatState(active));
        Assert.Equal(new ServerActivityHeartbeat("infection", "live"), GameModeBridgePolicy.ToServerActivity(active, null));
        Assert.Equal(new ServerActivityHeartbeat("infection", "warmup"), GameModeBridgePolicy.ToServerActivity(active with { Lifecycle = GameModeLifecycleState.Warmup }, null));
        Assert.Equal(new ServerActivityHeartbeat("warmup", "waiting"), GameModeBridgePolicy.ToServerActivity(active, "warmup"));
        Assert.False(GameModeBridgePolicy.MatchesProviderHeartbeat(new() { GameModeId = "infection", GameModeRevision = 10 }, active));
        Assert.True(GameModeBridgePolicy.MatchesProviderHeartbeat(new() { GameModeId = "infection", GameModeRevision = 11 }, active));
        Assert.False(GameModeBridgePolicy.CanPublishMatchTelemetry(false, null, active.Lifecycle, coreModeId: active.ModeId));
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

    [Fact]
    public void Web_start_keeps_game_edits_and_uses_the_saved_preparation()
    {
        var runtime = new FakeRuntime { Loaded = true, SelectedMode = "random" };
        var result = GameModeBridgePolicy.Apply(runtime, "GAME_MODE_START", "random", new Dictionary<string, string>(), 20);
        Assert.True(result.Success);
        Assert.Equal(0, runtime.Selections);
        Assert.Equal(1, runtime.Starts);
        Assert.Null(runtime.Warmup);
    }

    [Fact]
    public void Heartbeat_exposes_only_safe_shared_overrides()
    {
        var state = new ActiveGameModeState("competitive", GameModeLifecycleState.Lobby, 37, 7)
        {
            CvarOverrides = new Dictionary<string, string> { ["mp_freezetime"] = "7", ["sv_cheats"] = "0" }
        };
        var heartbeat = System.Text.Json.JsonSerializer.SerializeToElement(
            GameModeBridgePolicy.ToHeartbeatState(state), CaorenCupPlugin.CreatePluginJsonOptions());
        Assert.Equal(37, heartbeat.GetProperty("warmupSeconds").GetInt32());
        var values = heartbeat.GetProperty("cvarOverrides");
        Assert.Equal("7", values.GetProperty("mp_freezetime").GetString());
        Assert.False(values.TryGetProperty("sv_cheats", out _));
    }

    private sealed class FakeRuntime : ICaorenCupGameModeRuntime
    {
        public bool Loaded, RejectSelection;
        public int Starts, Selections, Overrides, Stops;
        public string SelectedMode = "competitive";
        public int? Warmup;
        public string? Map;
        public GameModeLifecycleState Lifecycle = GameModeLifecycleState.Lobby;
        public ActiveGameModeState State => new(SelectedMode, Lifecycle, 15, 1);
        public IReadOnlyList<GameModeDescriptor> AvailableModes => Loaded ? [
            new("duel", "Duel", "Duel", [], null, 15, [new("mp_freezetime", GameModeCvarType.Integer, "3")]),
            new("infection", "生化模式", "CaorenCupGamemode_Infection", ["de_dust2", "de_mirage"], null, 15, []),
            new("random", "随机乱斗", "Random", [], null, 15,
            [new("css_random_cards", GameModeCvarType.Text, "all"),
             new("mp_maxrounds", GameModeCvarType.Integer, "24", "24", "24", WebEditable: false, GameEditable: false)])] : [];
        public GameModeResult SelectMode(string modeId) { Selections++; return RejectSelection ? GameModeResult.Fail("blocked") : GameModeResult.Ok("selected"); }
        public GameModeResult SetOverride(string name, string value, bool webSource) { Overrides++; return GameModeResult.Ok("set"); }
        public GameModeResult Start(string? mapName = null, int? warmupSeconds = null) { Starts++; Map = mapName; Warmup = warmupSeconds; return GameModeResult.Ok("started"); }
        public GameModeResult Stop() { Stops++; return GameModeResult.Ok("stopped"); }
        public string GetStatusText() => "test";
    }
}
