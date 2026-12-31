using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using CounterStrikeSharp.API;
using CaotaiCup;
using CaotaiCup.Contracts;
using CaotaiCup.Core;
using CaotaiCup.Features;
using CounterStrikeSharp.API.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using BridgePlugin = CaotaiCupPlugin.CaotaiCupPlugin;

namespace CaotaiCupPlugin.Tests;

[Collection("Match authority")]
public sealed class DuelTelemetryGateTests
{
    [Fact]
    public async Task Real_core_local_lifecycle_isolates_statistics_until_restore_completes()
    {
        using var core = new CoreFixture();
        var bridge = CreateBridgeWithoutEngine();
        var outbound = Field<Channel<PluginOutboundMessage>>(bridge, "_outboundQueue").Reader;
        var stats = Field<Dictionary<string, LocalPlayerStats>>(bridge, "_stats");
        var order = Field<HeartbeatResponseOrder>(bridge, "_heartbeatResponseOrder");
        var batch = Field<PluginTelemetryBatchBuffer>(bridge, "_telemetryBatch");
        var webState = new PluginHeartbeatResponse { MatchId = "ordinary", CurrentRound = 7, ScoreCT = 4, ScoreT = 2 };

        // Selecting (but not starting) is not a local match and must not clear an existing formal batch.
        // A new event from the staging phase itself is not a formal event.
        SetField(bridge, "_currentMatchId", webState.MatchId);
        SetField(bridge, "_currentRound", webState.CurrentRound);
        SetField(bridge, "_scoreCt", webState.ScoreCT);
        stats.Add("player", new LocalPlayerStats { Name = "Player", Kills = 3 });
        Assert.True(batch.TryAdd("weapon_fire", new { round = 7 }));
        QueueShot(bridge);
        Assert.Equal(1, batch.Count);
        Assert.Equal(7, Field<int>(bridge, "_currentRound"));
        var beforeWarmup = order.NextRequest();

        Assert.True(core.Runtime.Start().Success);
        Assert.Equal(GameModeLifecycleState.Warmup, core.Runtime.State.Lifecycle);
        AssertIsolated(bridge, batch);
        Assert.Empty(stats);
        Assert.True(outbound.TryRead(out var lastOrdinaryBatch));
        Assert.Equal("ordinary", lastOrdinaryBatch.MatchId);
        Assert.Equal(PluginOutboundKind.EventBatch, lastOrdinaryBatch.Kind);
        Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<PluginTelemetryEvent>>(lastOrdinaryBatch.Body));
        Assert.Equal(HeartbeatResponseDisposition.Expired, ApplyHeartbeat(bridge, beforeWarmup, webState));
        Assert.Equal(HeartbeatResponseDisposition.Stale, ApplyHeartbeat(bridge, order.NextRequest(), webState));
        AssertIsolated(bridge, batch);

        core.FinishWarmup();
        Assert.Equal(GameModeLifecycleState.Live, core.Runtime.State.Lifecycle);
        AssertIsolated(bridge, batch);
        var live = core.Runtime.State;
        Assert.False(GameModeBridgePolicy.Apply(core.Runtime, "GAME_MODE_STOP", "", new Dictionary<string, string>()).Success);
        Assert.Equal(live, core.Runtime.State);
        Assert.Equal(0, core.Provider.StopCalls);

        Assert.True(core.Runtime.Stop().Pending);
        Assert.Equal(GameModeLifecycleState.Stopping, core.Runtime.State.Lifecycle);
        AssertIsolated(bridge, batch);

        core.Provider.StopResult = GameModeResult.Fail("restore failed");
        Assert.False(core.Runtime.Stop().Success);
        Assert.Equal(GameModeLifecycleState.Error, core.Runtime.State.Lifecycle);
        AssertIsolated(bridge, batch);
        var duringRestore = order.NextRequest();
        Assert.Equal(HeartbeatResponseDisposition.Stale, ApplyHeartbeat(bridge, duringRestore, webState));

        // Model the actual cleanup round: bridge Pre, Core releases ownership, bridge Post.
        Call(bridge, "CaptureLocalMatchAtRoundStart", null, null);
        core.Provider.StopResult = GameModeResult.Ok("restored");
        Assert.True(core.Runtime.Stop().Success);
        Assert.Equal(GameModeLifecycleState.Stopped, core.Runtime.State.Lifecycle);
        Assert.Equal("duel", core.Runtime.State.ModeId);
        Assert.False(core.Runtime.IsLocalMatchActive);
        Assert.Equal(HookResult.Continue, bridge.OnRoundStart(null!, null!));
        Assert.Equal(0, Field<int>(bridge, "_currentRound"));
        Assert.False(order.IsCurrentGeneration(duringRestore.BarrierGeneration));
        Assert.Equal(HeartbeatResponseDisposition.Expired, ApplyHeartbeat(bridge, duringRestore, webState));
        Assert.Null(Field<string?>(bridge, "_currentMatchId"));
        Assert.False(outbound.TryRead(out _));

        QueueShot(bridge);
        Assert.Equal(0, batch.Count); // A restored server has not started the next formal match.
        var reset = await WebCommandGameThreadDispatcher.ScheduleTransactionAsync(apply => apply(),
            new PluginCommand { Type = "RESET_LIVE_MATCH_STATS" }, () => core.Runtime.IsLocalMatchActive,
            _ => Task.FromResult(true));
        Assert.Equal(PluginCommandTransactionDisposition.Applied, reset);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Web_started_infection_can_be_stopped_through_both_local_guards(bool finishWarmup)
    {
        using var core = new CoreFixture(infection: true);
        var bridge = CreateBridgeWithoutEngine();
        var order = Field<HeartbeatResponseOrder>(bridge, "_heartbeatResponseOrder");
        var beforeStart = order.NextRequest();
        Assert.Equal(PluginCommandTransactionDisposition.Applied, await ApplyWebCommand(bridge, "GAME_MODE_START"));
        Assert.True(core.Runtime.IsLocalMatchActive);
        Assert.Equal(GameModeLifecycleState.Warmup, core.Runtime.State.Lifecycle);
        var matchId = Assert.IsType<string>(core.Runtime.State.MatchId);
        if (finishWarmup)
        {
            core.FinishWarmup();
            Assert.Equal(GameModeLifecycleState.Live, core.Runtime.State.Lifecycle);
            Assert.Equal(matchId, core.Runtime.State.MatchId);
        }

        // A stale generation can be finalized, but it must not reach Core.Stop().
        await ApplyWebCommand(bridge, "GAME_MODE_STOP", beforeStart.BarrierGeneration);
        Assert.Equal(0, core.Provider.StopCalls);

        Assert.Equal(PluginCommandTransactionDisposition.Applied, await ApplyWebCommand(bridge, "GAME_MODE_STOP"));
        Assert.Equal(1, core.Provider.StopCalls);
        Assert.Equal(GameModeLifecycleState.Stopping, core.Runtime.State.Lifecycle);
        Assert.Equal(matchId, core.Runtime.State.MatchId);
        Assert.True(core.Runtime.IsLocalMatchActive);
        AssertIsolated(bridge, Field<PluginTelemetryBatchBuffer>(bridge, "_telemetryBatch"));

        core.Provider.StopResult = GameModeResult.Ok("restored");
        Assert.Equal(PluginCommandTransactionDisposition.Applied, await ApplyWebCommand(bridge, "GAME_MODE_STOP"));
        Assert.Equal(2, core.Provider.StopCalls);
        Assert.Equal(GameModeLifecycleState.Stopped, core.Runtime.State.Lifecycle);
        Assert.False(core.Runtime.IsLocalMatchActive);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Manual_infection_start_cannot_be_stopped_by_web_even_after_a_web_started_match(bool firstStartFromWeb)
    {
        using var core = new CoreFixture(infection: true);
        var bridge = CreateBridgeWithoutEngine();
        string? previousWebMatchId = null;
        if (firstStartFromWeb)
        {
            Assert.Equal(PluginCommandTransactionDisposition.Applied, await ApplyWebCommand(bridge, "GAME_MODE_START"));
            previousWebMatchId = Assert.IsType<string>(core.Runtime.State.MatchId);
            QueueShot(bridge); // Observe the first start, but not the gap before the manual restart.
            core.Provider.StopResult = GameModeResult.Ok("restored");
            Assert.True(core.Runtime.Stop().Success);
        }

        Assert.True(core.Runtime.Start().Success);
        Assert.True(core.Runtime.IsLocalMatchActive);
        Assert.NotEqual(previousWebMatchId, core.Runtime.State.MatchId);
        var state = core.Runtime.State;
        var stopCalls = core.Provider.StopCalls;
        Assert.Equal(PluginCommandTransactionDisposition.Rejected, await ApplyWebCommand(bridge, "GAME_MODE_STOP"));
        Assert.Equal(stopCalls, core.Provider.StopCalls);
        Assert.Equal(state, core.Runtime.State);
    }

    [Theory]
    [InlineData("GAME_MODE_START")]
    [InlineData("GAME_MODE_SELECT")]
    [InlineData("RESET_LIVE_MATCH_STATS")]
    [InlineData("MATCH_RUNTIME_COMMAND")]
    [InlineData("EXECUTE_SERVER_COMMAND")]
    public async Task Web_started_infection_does_not_unlock_other_web_commands(string type)
    {
        using var core = new CoreFixture(infection: true);
        var bridge = CreateBridgeWithoutEngine();
        Assert.Equal(PluginCommandTransactionDisposition.Applied, await ApplyWebCommand(bridge, "GAME_MODE_START"));
        var state = core.Runtime.State;
        Assert.Equal(GameModeLifecycleState.Warmup, state.Lifecycle);
        Assert.Equal(PluginCommandTransactionDisposition.Rejected, await ApplyWebCommand(bridge, type));
        Assert.Equal(state, core.Runtime.State);
        Assert.Equal(0, core.Provider.StopCalls);
    }

    [Fact]
    public async Task Web_infection_stop_privilege_does_not_transfer_to_another_bridge_instance()
    {
        using var core = new CoreFixture(infection: true);
        var bridge = CreateBridgeWithoutEngine();
        Assert.Equal(PluginCommandTransactionDisposition.Applied, await ApplyWebCommand(bridge, "GAME_MODE_START"));
        Assert.True(core.Runtime.IsLocalMatchActive);
        Assert.Equal(PluginCommandTransactionDisposition.Rejected,
            await ApplyWebCommand(CreateBridgeWithoutEngine(), "GAME_MODE_STOP"));
        Assert.Equal(0, core.Provider.StopCalls);
    }

    private static Task<PluginCommandTransactionDisposition> ApplyWebCommand(BridgePlugin bridge, string type, long? generation = null)
    {
        Call(bridge, "ObserveLocalMatchOnGameThread"); // In production the heartbeat observes ownership before it is sent.
        var command = new PluginCommand
        {
            Type = type,
            Payload = JsonSerializer.SerializeToElement(new { modeId = "infection", mapName = "de_dust2", command = "mp_restartgame 1" }),
        };
        generation ??= Field<HeartbeatResponseOrder>(bridge, "_heartbeatResponseOrder").NextRequest().BarrierGeneration;
        return bridge.SchedulePluginCommandOnGameThreadAsync(new(command, null, generation.Value), apply => apply(), () => "de_dust2");
    }

    [Fact]
    public void Back_to_back_web_matches_never_relabel_buffered_telemetry()
    {
        var bridge = CreateBridgeWithoutEngine();
        var outbound = Field<Channel<PluginOutboundMessage>>(bridge, "_outboundQueue").Reader;
        var batch = Field<PluginTelemetryBatchBuffer>(bridge, "_telemetryBatch");
        var buttons = Field<Dictionary<ulong, PlayerButtons>>(bridge, "_previousButtonsBySteamId");
        buttons.Add(1, PlayerButtons.Jump);
        SetField(bridge, "_currentMatchId", "first");
        Assert.True(batch.TryAdd("player_jump", new { round = 10 }));
        Call(bridge, "SwitchTelemetryMatch", "second");
        Assert.True(batch.TryAdd("player_crouch_sample", new { round = 1 }));
        Call(bridge, "FlushTelemetryBatch");

        Assert.True(outbound.TryRead(out var previous));
        Assert.Equal("first", previous.MatchId);
        Assert.Equal("player_jump", Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<PluginTelemetryEvent>>(previous.Body)).Type);
        Assert.True(outbound.TryRead(out var current));
        Assert.Equal("second", current.MatchId);
        Assert.Equal("player_crouch_sample", Assert.Single(Assert.IsAssignableFrom<IReadOnlyList<PluginTelemetryEvent>>(current.Body)).Type);
        Assert.False(outbound.TryRead(out _));
        Assert.Empty(buttons);
    }

    [Fact]
    public void An_unattributed_batch_is_not_attached_to_the_first_web_match()
    {
        var bridge = CreateBridgeWithoutEngine();
        var batch = Field<PluginTelemetryBatchBuffer>(bridge, "_telemetryBatch");
        Assert.True(batch.TryAdd("weapon_fire", new { round = 7 }));
        Call(bridge, "SwitchTelemetryMatch", "first");
        Assert.Equal(0, batch.Count);
        Assert.False(Field<Channel<PluginOutboundMessage>>(bridge, "_outboundQueue").Reader.TryRead(out _));
    }

    [Fact]
    public void Active_nonlocal_mode_still_publishes_match_telemetry()
    {
        using var core = new CoreFixture(local: false);
        var bridge = CreateBridgeWithoutEngine();
        SetField(bridge, "_currentMatchId", "web-match");
        Assert.True(core.Runtime.Start().Success);
        core.FinishWarmup();
        Assert.Equal(GameModeLifecycleState.Live, core.Runtime.State.Lifecycle);
        Assert.False(core.Runtime.IsLocalMatchActive);

        QueueShot(bridge);
        Assert.Equal(1, Field<PluginTelemetryBatchBuffer>(bridge, "_telemetryBatch").Count);
        Assert.Equal("web-match", Field<string?>(bridge, "_currentMatchId"));
    }

    [Theory]
    [InlineData("CONFIGURE_DUEL_MODE", false)]
    [InlineData("configure_duel_mode", true)]
    [InlineData("RESET_LIVE_MATCH_STATS", true)]
    [InlineData("APPLY_TEAM_ASSIGNMENTS", true)]
    [InlineData("CLEAR_TEAM_ASSIGNMENTS", true)]
    [InlineData("MATCH_RUNTIME_COMMAND", true)]
    [InlineData("GAME_MODE_STOP", true)]
    [InlineData("EXECUTE_SERVER_COMMAND", true)]
    public async Task Dispatcher_rejects_legacy_or_local_match_control_before_application(string type, bool startLocal)
    {
        using var core = new CoreFixture();
        Action? scheduled = null;
        var calls = 0;
        var task = WebCommandGameThreadDispatcher.ScheduleTransactionAsync(apply => scheduled = apply,
            new PluginCommand { Type = type, Payload = JsonSerializer.SerializeToElement(new { command = "mp_restartgame 1" }) },
            () => core.Runtime.IsLocalMatchActive, _ => { calls++; return Task.FromResult(true); });
        if (startLocal) Assert.True(core.Runtime.Start().Success);
        Assert.NotNull(scheduled);
        scheduled();

        Assert.Equal(PluginCommandTransactionDisposition.Rejected, await task);
        Assert.Equal(0, calls);
    }

    [Theory]
    [InlineData("changelevel de_dust2")]
    [InlineData("HOST_WORKSHOP_MAP 123")]
    [InlineData("mp_restartgame 1")]
    [InlineData("sv_showimpacts_time 4")]
    public async Task Delayed_match_control_rechecks_local_ownership_at_execution(string command)
    {
        using var core = new CoreFixture();
        Action? scheduled = null;
        var calls = 0;
        var task = WebCommandGameThreadDispatcher.ScheduleDelayedExecution(execute => scheduled = execute,
            () => WebCommandGameThreadDispatcher.TryExecuteServerCommand(command, () => core.Runtime.IsLocalMatchActive, () => calls++));
        Assert.True(core.Runtime.Start().Success);
        Assert.NotNull(scheduled);
        scheduled();

        Assert.False(await task);
        Assert.Equal(0, calls);
        core.Provider.StopResult = GameModeResult.Ok("restored");
        Assert.True(core.Runtime.Stop().Success);
        Assert.True(WebCommandGameThreadDispatcher.TryExecuteServerCommand(command, () => core.Runtime.IsLocalMatchActive, () => calls++));
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("css_duelbridge_begin")]
    [InlineData("css_duelbridge_cleanup_restart")]
    [InlineData("css_duelbridge_round_start")]
    [InlineData("css_duelbridge_cvar_ready 1")]
    [InlineData("css_duel start")]
    [InlineData("css_duelstop")]
    [InlineData("css_gm duel start")]
    public void Raw_web_commands_cannot_reach_old_or_local_duel_endpoints(string command) =>
        Assert.False(BridgeServerCommandPolicy.IsAllowed(command));

    [Fact]
    public void Unloading_blocks_plugin_continuations()
    {
        var method = typeof(BridgePlugin).GetMethod("ShouldProcessPluginContinuation", BindingFlags.Static | BindingFlags.NonPublic)!;
        Assert.False(Assert.IsType<bool>(method.Invoke(null, [true])));
        Assert.True(Assert.IsType<bool>(method.Invoke(null, [false])));
    }

    private static BridgePlugin CreateBridgeWithoutEngine()
    {
        // BasePlugin registers native listeners in its constructor. Only initialize the
        // managed fields used by command handling, telemetry and heartbeat isolation.
        var bridge = (BridgePlugin)RuntimeHelpers.GetUninitializedObject(typeof(BridgePlugin));
        bridge.Logger = NullLogger.Instance;
        SetField(bridge, "_heartbeatResponseOrder", new HeartbeatResponseOrder());
        SetField(bridge, "_telemetryBatch", new PluginTelemetryBatchBuffer(16));
        SetField(bridge, "_outboundQueue", Channel.CreateUnbounded<PluginOutboundMessage>());
        SetField(bridge, "_stats", new Dictionary<string, LocalPlayerStats>());
        SetField(bridge, "_roundHealthBySteamId", new Dictionary<string, int>());
        SetField(bridge, "_previousButtonsBySteamId", new Dictionary<ulong, PlayerButtons>());
        return bridge;
    }

    private static void AssertIsolated(BridgePlugin bridge, PluginTelemetryBatchBuffer batch)
    {
        QueueShot(bridge);
        // Null engine events are deliberate: the guards must run before reading event data or the engine.
        Assert.Equal(HookResult.Continue, bridge.OnRoundStart(null!, null!));
        Assert.Equal(HookResult.Continue, bridge.OnRoundEnd(null!, null!));
        Assert.Equal(HookResult.Continue, bridge.OnPlayerDeath(null!, null!));
        Assert.Equal(HookResult.Continue, bridge.OnPlayerHurt(null!, null!));
        Call(bridge, "QueueSnapshot");
        Assert.False(Assert.IsType<bool>(Call(bridge, "IsTeamAssignmentActiveForCurrentRound")));
        Assert.Equal(0, batch.Count);
        Assert.Null(Field<string?>(bridge, "_currentMatchId"));
        Assert.Equal(0, Field<int>(bridge, "_currentRound"));
        Assert.Equal(0, Field<int>(bridge, "_scoreCt"));
        Assert.Equal(0, Field<int>(bridge, "_scoreT"));
    }

    private static void QueueShot(BridgePlugin bridge) => Call(bridge, "QueueEvent", "weapon_fire", new { round = 1 });

    private static HeartbeatResponseDisposition ApplyHeartbeat(BridgePlugin bridge, HeartbeatRequestStamp request, PluginHeartbeatResponse state) =>
        Assert.IsType<HeartbeatResponseDisposition>(Call(bridge, "ApplyHeartbeatStateOnGameThread", state, request.Sequence));

    private static object? Call(BridgePlugin bridge, string name, params object?[] args) =>
        typeof(BridgePlugin).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(bridge, args);

    private static T Field<T>(BridgePlugin bridge, string name) =>
        (T)typeof(BridgePlugin).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(bridge)!;

    private static void SetField(BridgePlugin bridge, string name, object? value) =>
        typeof(BridgePlugin).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(bridge, value);

    private sealed class CoreFixture : IDisposable
    {
        private Action? _warmupElapsed;
        private readonly CoreApi _api;
        public TestProvider Provider { get; }
        public GameModeRuntime Runtime { get; }

        public CoreFixture(bool local = true, bool infection = false)
        {
            Provider = local ? new LocalProvider(infection ? "infection" : "duel") : new TestProvider("competitive");
            Runtime = new GameModeRuntime(new ManagedCvarScope(), (_, callback) => _warmupElapsed = callback,
                _ => { }, () => infection ? "de_dust2" : "de_mirage", _ => { });
            _api = new CoreApi(Runtime);
            CaotaiCupGameModeRegistry.Register(Provider);
            CaotaiCupCoreAccess.Publish(_api);
            Assert.True(Runtime.SelectMode(Provider.Descriptor.Id).Success);
        }

        public void FinishWarmup() => _warmupElapsed!();

        public void Dispose()
        {
            Provider.StopResult = GameModeResult.Ok("restored");
            Runtime.Dispose();
            CaotaiCupCoreAccess.Withdraw(_api);
            CaotaiCupGameModeRegistry.Unregister(Provider);
        }
    }

    private class TestProvider(string modeId) : ICaotaiCupGameModeProvider
    {
        public GameModeDescriptor Descriptor { get; } = new(modeId, "Test mode", "Test", [], null, 15, []);
        public GameModeResult StopResult { get; set; } = GameModeResult.Ok("waiting for restart") with { Pending = true };
        public int StopCalls { get; private set; }
        public GameModeResult ValidateStart(GameModeStartRequest request, GameModeRuntimeContext context) => GameModeResult.Ok("validated");
        public GameModeResult OnWarmupStarted(GameModeRuntimeContext context) => GameModeResult.Ok("warmup");
        public GameModeResult OnLiveStarted(GameModeRuntimeContext context) => GameModeResult.Ok("live");
        public GameModeResult OnStopped(GameModeRuntimeContext context) { StopCalls++; return StopResult; }
    }

    private sealed class LocalProvider(string modeId) : TestProvider(modeId), ICaotaiCupLocalGameModeProvider
    {
        public void HandleCommand(IReadOnlyList<string> args, ActiveGameModeState state, Action<string> reply) { }
    }

    private sealed class CoreApi(ICaotaiCupGameModeRuntime modes) : ICaotaiCupCoreApi
    {
        public int ContractVersion => CaotaiCupCoreAccess.CurrentContractVersion;
        public ICaotaiCupGameModeRuntime GameModes => modes;
        public CaotaiCupConfig Config => throw new NotSupportedException();
        public ManagedCvarScope ManagedCvars => throw new NotSupportedException();
        public string LegacyConfigPath => throw new NotSupportedException();
        public string ModulesDirectory => throw new NotSupportedException();
        public void SaveConfig() => throw new NotSupportedException();
    }
}
