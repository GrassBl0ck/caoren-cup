using CaorenCup.Contracts;
using CaorenCup.Core;
using CaorenCup.Features;
using CaorenCup.Gamemodes.Deathmatch;
using CaorenCup.Gamemodes.Warmup;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

[Collection("Game mode state")]
public sealed class WaitingModeTests
{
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
            Assert.Equal("当前模式：deathmatch | 状态：运行中 | 已选：formal（待开赛）", runtime.GetStatusText());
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

    private sealed class FormalProvider : ICaorenCupGameModeProvider
    {
        public GameModeDescriptor Descriptor { get; } = new("waiting-formal-test", "formal", "formal", [], null, 1, []);
        public GameModeResult ValidateStart(GameModeStartRequest request, GameModeRuntimeContext context) => GameModeResult.Ok("ready");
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
