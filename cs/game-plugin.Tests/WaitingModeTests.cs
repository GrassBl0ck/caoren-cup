using System.Runtime.CompilerServices;
using CaorenCup.Contracts;
using CaorenCup.Core;
using CaorenCup.Features;
using CaorenCup.Gamemodes.Deathmatch;
using CaorenCup.Gamemodes.Rush;
using CaorenCup.Gamemodes.Warmup;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

[Collection("Game mode state")]
public sealed class WaitingModeTests
{
    [Theory]
    [InlineData("competitive")]
    [InlineData("rush")]
    [InlineData("unbalanced")]
    [InlineData("ability")]
    [InlineData("infection")]
    [InlineData("random")]
    [InlineData("chaos")]
    public void Selection_and_options_survive_failed_start_and_map_change_until_cancelled(string id)
    {
        CaorenCupPracticeState.EnterSleep();
        var events = new List<string>();
        var warmup = new WaitingProvider("warmup", events);
        var mode = new FormalProvider(id) { Ready = false };
        var timers = new PriorityQueue<Action, float>();
        var map = "de_dust2";
        using var runtime = new GameModeRuntime(new ManagedCvarScope(), (delay, run) => timers.Enqueue(run, delay),
            _ => { }, () => map, events.Add) { LoadChaosBaseline = () => null };
        // Supply only the managed runtime: the normal Core constructor requires a running CS2 engine.
        var core = (CaorenCupCorePlugin)RuntimeHelpers.GetUninitializedObject(typeof(CaorenCupCorePlugin));
        typeof(CaorenCupCorePlugin).GetProperty(nameof(core.GameModes))!.SetValue(core, runtime);
        CaorenCupGameModeRegistry.Register(warmup);
        CaorenCupGameModeRegistry.Register(mode);
        try
        {
            runtime.StartDefaultWaitingMode();
            Assert.True(runtime.SelectMode(id).Success);
            Assert.True(runtime.SetOverride("setting", "7", false).Success);
            Assert.False(core.StartNamedMode("warmup", 1).Success);
            Assert.False(core.StartNamedMode("duel", 1).Success);
            Assert.False(core.StartNamedMode(id, 2).Success);
            var first = core.ApplyMatchAdminAction(new(MatchAdminAction.Start));
            if (id is "random" or "chaos")
            {
                Assert.True(first.Success);
                timers.Dequeue()(); // Deferred validation fails before the preset is applied.
            }
            else
            {
                Assert.False(first.Success);
                Assert.DoesNotContain("stop:warmup", events);
            }
            Assert.Equal("warmup", runtime.RunningWaitingMode?.Id);
            Assert.Equal(id, runtime.State.ModeId);
            Assert.Null(runtime.State.MatchId);
            Assert.True(core.ReadMatchAdminState().CanStop);

            map = "de_inferno";
            runtime.ReapplyWaitingModeAfterMapChange();
            mode.Ready = true;
            Assert.True(core.StartNamedMode(id, 1).Success);
            while (timers.TryDequeue(out var run, out _)) run();
            Assert.Equal(GameModeLifecycleState.Live, runtime.State.Lifecycle);
            Assert.Equal("de_inferno", mode.LastRequest!.MapName);
            Assert.Equal("7", mode.LastRequest.Overrides["setting"]);
            Assert.True(runtime.Stop().Success);
            Assert.Null(runtime.State.ModeId);
            Assert.False(core.StartNamedMode(id, 1).Success);
        }
        finally
        {
            CaorenCupGameModeRegistry.Unregister(mode);
            CaorenCupGameModeRegistry.Unregister(warmup);
        }
    }

    [Fact]
    public void Rush_keeps_its_countdown_during_its_own_required_map_change()
    {
        var mode = new RushGameModeProvider();
        var map = "de_dust2";
        var commands = new List<string>();
        Action? expire = null;
        using var runtime = new GameModeRuntime(new ManagedCvarScope(), (_, callback) => expire = callback,
            commands.Add, () => map, _ => { });
        CaorenCupGameModeRegistry.Register(mode);
        try
        {
            Assert.True(runtime.SelectMode("rush").Success);
            Assert.True(runtime.Start().Success);
            Assert.Contains($"changelevel {RushModePlan.MapName}", commands);
            runtime.InterruptWarmupOnMapEnd();
            map = RushModePlan.MapName;
            runtime.ReapplyWaitingModeAfterMapChange();
            Assert.Equal(GameModeLifecycleState.Warmup, runtime.State.Lifecycle);
            expire!();
            Assert.Equal(GameModeLifecycleState.Live, runtime.State.Lifecycle);
        }
        finally { CaorenCupGameModeRegistry.Unregister(mode); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Interrupted_countdown_disarms_the_old_timer_but_keeps_settings_for_retry(bool mapChange)
    {
        var events = new List<string>();
        var waiting = new WaitingProvider("warmup", events);
        var mode = new FormalProvider("competitive");
        var timers = new List<Action>();
        using var runtime = new GameModeRuntime(new ManagedCvarScope(), (_, callback) => timers.Add(callback),
            _ => { }, () => "de_dust2", events.Add);
        CaorenCupGameModeRegistry.Register(waiting);
        CaorenCupGameModeRegistry.Register(mode);
        try
        {
            runtime.SelectMode("competitive");
            Assert.True(runtime.SetOverride("setting", "4", false).Success);
            Assert.True(runtime.Start().Success);
            if (mapChange) runtime.InterruptWarmupOnMapEnd();
            else
            {
                mode.Ready = false;
                timers[0]();
            }
            Assert.Equal("competitive", runtime.State.ModeId);
            Assert.Equal(GameModeLifecycleState.Lobby, runtime.State.Lifecycle);
            Assert.Null(runtime.State.MatchId);
            Assert.False(CaorenCupMatchAuthority.IsOwned);
            mode.Ready = true;
            Assert.True(runtime.Start().Success);
            Assert.Equal("4", mode.LastRequest!.Overrides["setting"]);
            timers[0]();
            Assert.Equal(GameModeLifecycleState.Warmup, runtime.State.Lifecycle);
            timers[1]();
            Assert.Equal(GameModeLifecycleState.Live, runtime.State.Lifecycle);
        }
        finally
        {
            CaorenCupGameModeRegistry.Unregister(mode);
            CaorenCupGameModeRegistry.Unregister(waiting);
        }
    }

    [Fact]
    public void Startup_deathmatch_and_stop_to_warmup_never_start_a_formal_round_timer()
    {
        var events = new List<string>();
        var deathmatch = new WaitingProvider("deathmatch", events);
        var warmup = new WaitingProvider("warmup", events);
        using var runtime = Runtime(events);
        CaorenCupGameModeRegistry.Register(deathmatch);
        CaorenCupGameModeRegistry.Register(warmup);
        try
        {
            runtime.StartDefaultWaitingMode();
            Assert.Equal("deathmatch", runtime.RunningWaitingMode?.Id);
            Assert.True(runtime.Stop().Success);
            Assert.Equal("warmup", runtime.RunningWaitingMode?.Id);
            Assert.True(runtime.Stop().Success);
            Assert.Equal(["start:deathmatch", "stop:deathmatch", "start:warmup"], events);
            Assert.Null(runtime.State.MatchId);
        }
        finally
        {
            CaorenCupGameModeRegistry.Unregister(warmup);
            CaorenCupGameModeRegistry.Unregister(deathmatch);
        }
    }

    [Fact]
    public void Failed_waiting_mode_start_restores_the_previous_waiting_mode()
    {
        var events = new List<string>();
        var deathmatch = new WaitingProvider("deathmatch", events);
        var warmup = new WaitingProvider("warmup", events, failStart: true);
        using var runtime = Runtime(events);
        CaorenCupGameModeRegistry.Register(deathmatch);
        CaorenCupGameModeRegistry.Register(warmup);
        try
        {
            Assert.True(runtime.SelectMode("deathmatch").Success);
            Assert.False(runtime.SelectMode("warmup").Success);
            Assert.Equal("deathmatch", runtime.RunningWaitingMode?.Id);
            Assert.Equal(["start:deathmatch", "stop:deathmatch", "start:warmup", "stop:warmup", "start:deathmatch"], events);
        }
        finally
        {
            CaorenCupGameModeRegistry.Unregister(warmup);
            CaorenCupGameModeRegistry.Unregister(deathmatch);
        }
    }

    [Theory]
    [InlineData(true, "deathmatch")]
    [InlineData(false, "warmup")]
    public void Reloading_or_removing_the_active_waiting_provider_leaves_another_live_provider(
        bool loadsReplacement, string expected)
    {
        var events = new List<string>();
        var old = new WaitingProvider("deathmatch", events);
        var fresh = new WaitingProvider("deathmatch", events);
        var warmup = new WaitingProvider("warmup", events);
        using var runtime = Runtime(events);
        CaorenCupGameModeRegistry.Register(old);
        CaorenCupGameModeRegistry.Register(warmup);
        try
        {
            runtime.StartDefaultWaitingMode();
            CaorenCupGameModeRegistry.Unregister(old);
            if (loadsReplacement) CaorenCupGameModeRegistry.Register(fresh);

            Assert.True(runtime.RepairWaitingModeRegistration());
            Assert.Equal(expected, runtime.RunningWaitingMode?.Id);
            Assert.Equal(["start:deathmatch", "start:" + expected], events);
            Assert.False(runtime.RepairWaitingModeRegistration());
            Assert.Null(runtime.State.MatchId);
        }
        finally
        {
            CaorenCupGameModeRegistry.Unregister(fresh);
            CaorenCupGameModeRegistry.Unregister(warmup);
            CaorenCupGameModeRegistry.Unregister(old);
        }
    }

    [Fact]
    public void Waiting_modes_declare_the_approved_native_rules_without_formal_settings()
    {
        var deathmatch = DeathmatchPlugin.Mode;
        Assert.True(deathmatch.WaitingOnly);
        AssertSetting(deathmatch, "bot_quota", "0");
        AssertSetting(deathmatch, "mp_teammates_are_enemies", "1");
        AssertSetting(deathmatch, "mp_ignore_round_win_conditions", "1");
        AssertSetting(deathmatch, "mp_freezetime", "0");
        var warmup = WarmupPlugin.Mode;
        Assert.True(warmup.WaitingOnly);
        AssertSetting(warmup, "mp_warmup_pausetimer", "1");
        AssertSetting(warmup, "bot_quota", "0");
    }

    [Fact]
    public void Staging_a_formal_mode_does_not_interrupt_waiting_and_finish_returns_to_warmup()
    {
        var events = new List<string>();
        var deathmatch = new WaitingProvider("deathmatch", events);
        var warmup = new WaitingProvider("warmup", events);
        var formal = new FormalProvider();
        Action? timer = null;
        using var runtime = new GameModeRuntime(new ManagedCvarScope(), (_, callback) => timer = callback,
            _ => { }, () => "de_ancient", _ => { });
        CaorenCupGameModeRegistry.Register(deathmatch);
        CaorenCupGameModeRegistry.Register(warmup);
        CaorenCupGameModeRegistry.Register(formal);
        try
        {
            runtime.StartDefaultWaitingMode();
            Assert.Equal("当前模式：deathmatch | 状态：运行中", runtime.GetStatusText());
            Assert.True(runtime.SelectMode(formal.Descriptor.Id).Success);
            Assert.Equal("deathmatch", runtime.RunningWaitingMode?.Id);
            Assert.Equal("formal待开赛 | 等人中：deathmatch | /gm start 开始", runtime.GetStatusText());
            Assert.True(runtime.SuppressAutomaticBots);
            Assert.True(runtime.Start().Success);
            Assert.Equal("当前模式：formal | 状态：热身中（1 秒）", runtime.GetStatusText());
            Assert.False(runtime.SuppressAutomaticBots);
            Assert.Null(runtime.RunningWaitingMode);
            Assert.NotNull(timer);
            timer();
            Assert.Equal(GameModeLifecycleState.Live, runtime.State.Lifecycle);
            Assert.Equal("当前模式：formal | 状态：比赛中", runtime.GetStatusText());
            Assert.True(runtime.FinishLiveMatch()?.Success);
            Assert.Equal("warmup", runtime.RunningWaitingMode?.Id);
            Assert.True(runtime.SuppressAutomaticBots);
            Assert.Equal(["start:deathmatch", "stop:deathmatch", "start:warmup"], events);
        }
        finally
        {
            CaorenCupGameModeRegistry.Unregister(formal);
            CaorenCupGameModeRegistry.Unregister(warmup);
            CaorenCupGameModeRegistry.Unregister(deathmatch);
        }
    }

    [Theory]
    [InlineData("deathmatch", "deathmatch")]
    [InlineData(null, "warmup")]
    public void Hosted_match_releases_the_waiting_mode_then_restores_the_requested_fallback(string? oldMode, string expected)
    {
        var events = new List<string>();
        var deathmatch = new WaitingProvider("deathmatch", events);
        var warmup = new WaitingProvider("warmup", events);
        using var runtime = Runtime(events);
        var hosted = new object();
        CaorenCupGameModeRegistry.Register(deathmatch);
        CaorenCupGameModeRegistry.Register(warmup);
        try
        {
            runtime.StartDefaultWaitingMode();
            Assert.True(CaorenCupMatchAuthority.TryAcquire(hosted));
            Assert.False(runtime.SuppressAutomaticBots);
            Assert.True(runtime.SuspendWaitingForHostedMatch().Success);
            Assert.Null(runtime.RunningWaitingMode);
            runtime.ResumeWaitingAfterHostedMatch(oldMode);
            Assert.Null(runtime.RunningWaitingMode);
            CaorenCupMatchAuthority.Release(hosted);
            runtime.ResumeWaitingAfterHostedMatch(oldMode);
            Assert.Equal(expected, runtime.RunningWaitingMode?.Id);
        }
        finally
        {
            CaorenCupMatchAuthority.Release(hosted);
            CaorenCupGameModeRegistry.Unregister(warmup);
            CaorenCupGameModeRegistry.Unregister(deathmatch);
        }
    }

    [Fact]
    public void Published_hosted_mode_supersedes_waiting_and_never_falls_back_while_hosted_controls()
    {
        var events = new List<string>();
        var waiting = new WaitingProvider("deathmatch", events);
        var hosted = new HostedModeView();
        using var runtime = Runtime(events);
        CaorenCupGameModeRegistry.Register(waiting);
        CaorenCupMatchAdministration.PublishHosted(hosted);
        try
        {
            runtime.StartDefaultWaitingMode();
            Assert.Equal("deathmatch", CaorenCupMatchAdministration.GetActiveGameModeId(runtime));

            hosted.ControlsMatch = true;
            Assert.Null(CaorenCupMatchAdministration.GetActiveGameModeId(runtime));
            hosted.ActiveModeId = "ability";
            Assert.Equal("ability", CaorenCupMatchAdministration.GetActiveGameModeId(runtime));

            hosted.ControlsMatch = false;
            Assert.Equal("deathmatch", CaorenCupMatchAdministration.GetActiveGameModeId(runtime));
        }
        finally
        {
            CaorenCupMatchAdministration.WithdrawHosted(hosted);
            CaorenCupGameModeRegistry.Unregister(waiting);
        }
    }

    private sealed class HostedModeView : ICaorenCupHostedMatchAdministration
    {
        public bool ControlsMatch { get; set; }
        public string? ActiveModeId { get; set; }
        public MatchAdminState ReadMatchAdminState() => throw new NotSupportedException();
        public GameModeResult ApplyMatchAdminAction(MatchAdminRequest request) => throw new NotSupportedException();
    }

    private static void AssertSetting(GameModeDescriptor mode, string name, string value)
    {
        var setting = Assert.Single(mode.Cvars, item => item.Name == name);
        Assert.Equal(value, setting.DefaultValue);
        Assert.False(setting.WebEditable);
        Assert.False(setting.GameEditable);
    }

    private static GameModeRuntime Runtime(List<string> events) =>
        new(new ManagedCvarScope(), (_, _) => events.Add("timer"), _ => { }, () => "de_ancient", _ => { });

    private sealed class FormalProvider(string id = "waiting-formal-test") : ICaorenCupGameModeProvider
    {
        public bool Ready { get; set; } = true;
        public GameModeStartRequest? LastRequest { get; private set; }
        public GameModeDescriptor Descriptor { get; } = new(id, "formal", "formal", [], null, 1,
            [new("setting", GameModeCvarType.Integer, "1")]);
        public GameModeResult ValidateStart(GameModeStartRequest request, GameModeRuntimeContext context)
        {
            LastRequest = request;
            return VerifyWarmup(context);
        }
        public GameModeResult VerifyWarmup(GameModeRuntimeContext context) =>
            Ready ? GameModeResult.Ok("ready") : GameModeResult.Fail("not ready");
        public GameModeResult OnWarmupStarted(GameModeRuntimeContext context) => GameModeResult.Ok("warmup");
        public GameModeResult OnLiveStarted(GameModeRuntimeContext context) => GameModeResult.Ok("started");
        public GameModeResult OnStopped(GameModeRuntimeContext context) => GameModeResult.Ok("stopped");
    }

    private sealed class WaitingProvider(string id, List<string> events, bool failStart = false) : ICaorenCupWaitingModeProvider
    {
        public GameModeDescriptor Descriptor { get; } = new(id, id, id, [], null, 0, []) { WaitingOnly = true };
        public GameModeResult ValidateStart(GameModeStartRequest request, GameModeRuntimeContext context) => GameModeResult.Ok("ready");
        public GameModeResult OnWarmupStarted(GameModeRuntimeContext context) => GameModeResult.Fail("wrong entry point");
        public GameModeResult OnLiveStarted(GameModeRuntimeContext context)
        {
            events.Add("start:" + id);
            return failStart ? GameModeResult.Fail("failed") : GameModeResult.Ok("started");
        }
        public GameModeResult OnStopped(GameModeRuntimeContext context)
        {
            events.Add("stop:" + id);
            return GameModeResult.Ok("stopped");
        }
    }
}
