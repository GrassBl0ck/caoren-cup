using CaotaiCup.Contracts;
using CaotaiCup.Core;
using CaotaiCup.Features;
using Xunit;

namespace CaotaiCup.GamePlugin.Tests;

[Collection("Game mode state")]
public sealed class GameModeAnnouncementTests
{
    [Fact]
    public void Late_warmup_callbacks_cannot_start_a_different_mode_or_a_new_match()
    {
        CaotaiCupPracticeState.EnterSleep();
        var random = new Provider("random");
        var chaos = new Provider("chaos");
        var competitive = new Provider("competitive");
        var preparation = new Queue<Action>();
        Action? expire = null;
        void Schedule(float delay, Action callback)
        {
            if (delay < 1) preparation.Enqueue(callback);
            else expire = callback;
        }
        using var runtime = new GameModeRuntime(new ManagedCvarScope(), Schedule,
            _ => { }, () => "de_ancient", _ => { }) { LoadChaosBaseline = () => null };
        var matches = new HashSet<string>();
        var providers = new[] { random, chaos, competitive };
        foreach (var provider in providers) CaotaiCupGameModeRegistry.Register(provider);
        try
        {
            Action? previous = null;
            foreach (var provider in new[] { random, chaos, random, competitive })
            {
                Assert.True(runtime.SelectMode(provider.Descriptor.Id).Success);
                Assert.True(runtime.Start().Success);
                previous?.Invoke();
                Assert.Equal(GameModeLifecycleState.Warmup, runtime.State.Lifecycle);
                Assert.True(matches.Add(runtime.State.MatchId!));
                Assert.NotNull(expire);
                var current = expire;
                expire = null;
                // Chaos and Random stage preparation across multiple engine frames.
                while (preparation.TryDequeue(out var step)) step();
                if (previous != null)
                {
                    current();
                    Assert.Equal(GameModeLifecycleState.Live, runtime.State.Lifecycle);
                }
                Assert.True(runtime.Stop().Success);
                previous = current;
            }
        }
        finally
        {
            foreach (var provider in providers) CaotaiCupGameModeRegistry.Unregister(provider);
        }
    }

    [Fact]
    public void Mode_selection_warmup_live_and_stop_publish_once_from_the_real_runtime()
    {
        CaotaiCupPracticeState.EnterSleep();
        var provider = new Provider("message-lifecycle");
        CaotaiCupGameModeRegistry.Register(provider);
        var messages = new List<string>();
        Action? timer = null;
        using var runtime = new GameModeRuntime(new ManagedCvarScope(), (_, callback) => timer = callback,
            _ => { }, () => "de_ancient", messages.Add);
        try
        {
            Assert.True(runtime.SelectMode(provider.Descriptor.Id).Success);
            Assert.Single(messages);
            Assert.Contains("尚未启动", messages[0]);
            Assert.True(runtime.Start().Success);
            Assert.Equal(2, messages.Count);
            Assert.Equal(GameModeLifecycleState.Warmup, runtime.State.Lifecycle);
            Assert.NotNull(timer);
            timer!();
            timer(); // 迟到的重复回调不能再次通知 Live。
            Assert.Equal(3, messages.Count);
            Assert.Equal(GameModeLifecycleState.Live, runtime.State.Lifecycle);
            Assert.True(runtime.Stop().Success);
            Assert.Equal(4, messages.Count);
            Assert.Contains("已停止", messages[^1]);
        }
        finally { CaotaiCupGameModeRegistry.Unregister(provider); }
    }

    [Fact]
    public void Round_backups_use_engine_numbers_and_are_scoped_to_the_live_match()
    {
        CaotaiCupPracticeState.EnterSleep();
        var provider = new Provider("round-backup", []) { EndWarmupOnLive = true };
        CaotaiCupGameModeRegistry.Register(provider);
        var commands = new List<string>();
        var map = "de_ancient";
        Action? timer = null;
        using var runtime = new GameModeRuntime(new ManagedCvarScope(), (_, callback) => timer = callback,
            commands.Add, () => map, _ => { });
        try
        {
            Assert.True(runtime.SelectMode(provider.Descriptor.Id).Success);
            Assert.True(runtime.Start().Success);
            Assert.Null(runtime.GetRoundBackupFileName(1));
            Assert.NotNull(timer);
            timer();

            var first = runtime.GetRoundBackupFileName(1);
            Assert.NotNull(first);
            Assert.EndsWith("_round00.txt", first);
            Assert.EndsWith("_round09.txt", runtime.GetRoundBackupFileName(10));
            var prefix = first[..^"_round00.txt".Length];
            var prefixCommand = $"mp_backup_round_file {prefix}";
            Assert.Contains(prefixCommand, commands);
            Assert.True(commands.IndexOf(prefixCommand) < commands.IndexOf("mp_warmup_end"));

            map = "de_mirage";
            Assert.Null(runtime.GetRoundBackupFileName(1));
            Assert.True(runtime.Stop().Success);
            Assert.True(runtime.Start().Success);
            timer();
            Assert.NotEqual(first, runtime.GetRoundBackupFileName(1));
        }
        finally { CaotaiCupGameModeRegistry.Unregister(provider); }
    }

    [Fact]
    public void Round_restore_waits_for_the_requested_engine_round_and_ignores_expired_timers()
    {
        var provider = new Provider("round-restore");
        CaotaiCupGameModeRegistry.Register(provider);
        var commands = new List<string>();
        var messages = new List<string>();
        var timers = new List<Action>();
        using var runtime = new GameModeRuntime(new ManagedCvarScope(), (_, callback) => timers.Add(callback),
            commands.Add, () => "de_ancient", messages.Add);
        try
        {
            Assert.True(runtime.SelectMode(provider.Descriptor.Id).Success);
            Assert.True(runtime.Start().Success);
            timers[0]();

            Assert.True(runtime.RequestRoundRestore(3).Success);
            Assert.False(runtime.RequestRoundRestore(3).Success);
            Assert.False(runtime.ConfirmRoundRestore(4));
            Assert.Equal(0, runtime.RoundTimeline);
            Assert.Single(commands, command => command.StartsWith("mp_backup_restore_load_file "));
            timers[1]();
            Assert.False(runtime.RoundRestorePending);
            Assert.Contains("超时", messages[^1]);
            Assert.False(runtime.ConfirmRoundRestore(3));

            Assert.True(runtime.RequestRoundRestore(3).Success);
            timers[1]();
            Assert.True(runtime.RoundRestorePending);
            Assert.True(runtime.ConfirmRoundRestore(3));
            Assert.Equal(1, runtime.RoundTimeline);
            Assert.Contains("已恢复", messages[^1]);
            timers[2]();
            Assert.False(runtime.ConfirmRoundRestore(3));
            Assert.Contains("已恢复", messages[^1]);
        }
        finally { CaotaiCupGameModeRegistry.Unregister(provider); }
    }

    [Fact]
    public void Rejected_requests_do_not_publish_success_and_overrides_describe_deferred_application()
    {
        CaotaiCupPracticeState.EnterSleep();
        var provider = new Provider("message-cvar", [new("mp_freezetime", GameModeCvarType.Integer, "15", "0", "60")]);
        CaotaiCupGameModeRegistry.Register(provider);
        var messages = new List<string>();
        var runtime = new GameModeRuntime(new ManagedCvarScope(), (_, _) => { }, _ => { }, () => "de_ancient", messages.Add);
        try
        {
            Assert.False(runtime.Start().Success);
            Assert.False(runtime.SelectMode("does-not-exist").Success);
            Assert.Empty(messages);
            Assert.True(runtime.SelectMode(provider.Descriptor.Id).Success);
            messages.Clear();
            Assert.False(runtime.SetOverride("mp_freezetime", "61", false).Success);
            Assert.False(runtime.SetOverride("unknown", "1", false).Success);
            Assert.Empty(messages);
            Assert.True(runtime.SetOverride("mp_freezetime", "20", false).Success);
            Assert.Single(messages);
            Assert.Contains("mp_freezetime = 20", messages[0]);
            Assert.Contains("模式启动时应用", messages[0]);
        }
        finally { CaotaiCupGameModeRegistry.Unregister(provider); }
    }

    [Theory]
    [InlineData("random")]
    [InlineData("chaos")]
    [InlineData("competitive")]
    public void Queued_warmup_failure_does_not_announce_a_successful_start(string mode)
    {
        CaotaiCupPracticeState.EnterSleep();
        var provider = new Provider(mode) { RejectWarmup = true };
        var messages = new List<string>();
        var pending = new Queue<Action>();
        Action? expire = null;
        void Schedule(float delay, Action callback)
        {
            if (delay < 1) pending.Enqueue(callback);
            else expire = callback;
        }

        using var runtime = new GameModeRuntime(new ManagedCvarScope(), Schedule,
            _ => { }, () => "de_ancient", messages.Add)
        {
            LoadChaosBaseline = () => null,
            AfterNativePreset = pending.Enqueue
        };
        CaotaiCupGameModeRegistry.Register(provider);
        try
        {
            Assert.True(runtime.SelectMode(mode).Success);
            messages.Clear();
            Assert.True(runtime.Start().Success);
            Assert.Contains("正在准备", Assert.Single(messages));
            while (pending.TryDequeue(out var step)) step();
            Assert.NotNull(expire);
            expire();
            Assert.DoesNotContain(messages, m => m.Contains("已启动") || m.Contains("已进入正式比赛"));
            Assert.Single(messages, m => m.Contains("资源未就绪"));
            Assert.NotEqual(GameModeLifecycleState.Live, runtime.State.Lifecycle);
        }
        finally { CaotaiCupGameModeRegistry.Unregister(provider); }
    }

    [Fact]
    public void Warmup_failure_never_announces_success()
    {
        CaotaiCupPracticeState.EnterSleep();
        var provider = new Provider("message-failure") { RejectWarmup = true };
        CaotaiCupGameModeRegistry.Register(provider);
        var messages = new List<string>();
        var runtime = new GameModeRuntime(new ManagedCvarScope(), (_, _) => { }, _ => { }, () => "de_ancient", messages.Add);
        try
        {
            runtime.SelectMode(provider.Descriptor.Id);
            messages.Clear();
            Assert.False(runtime.Start().Success);
            Assert.Empty(messages);
            Assert.Equal(GameModeLifecycleState.Error, runtime.State.Lifecycle);
        }
        finally { CaotaiCupGameModeRegistry.Unregister(provider); }
    }

    [Fact]
    public void A_failed_feature_reset_prevents_the_match_from_arming_its_live_timer()
    {
        CaotaiCupPracticeState.EnterSleep();
        var mode = new Provider("reset-failure") { ResetWarmup = true };
        CaotaiCupGameModeRegistry.Register(mode);
        var timers = new List<Action>();
        using var runtime = new GameModeRuntime(new ManagedCvarScope(), (_, callback) => timers.Add(callback),
            _ => { }, () => "de_mirage", _ => { }, () => throw new InvalidOperationException("模块尚未恢复"));
        try
        {
            Assert.True(runtime.SelectMode(mode.Descriptor.Id).Success);
            var started = runtime.Start();
            Assert.False(started.Success);
            Assert.Contains("模块尚未恢复", started.Message);
            Assert.Empty(timers);
            Assert.Equal(GameModeLifecycleState.Error, runtime.State.Lifecycle);
        }
        finally { CaotaiCupGameModeRegistry.Unregister(mode); }
    }

    [Fact]
    public void Old_warmup_timer_cannot_start_a_replacement_match_early()
    {
        CaotaiCupPracticeState.EnterSleep();
        var provider = new Provider("timer-generation");
        CaotaiCupGameModeRegistry.Register(provider);
        var timers = new List<Action>();
        using var runtime = new GameModeRuntime(new ManagedCvarScope(), (_, callback) => timers.Add(callback), _ => { }, () => "de_ancient", _ => { });
        try
        {
            runtime.SelectMode(provider.Descriptor.Id); runtime.Start(); runtime.Stop(); runtime.Start();
            timers[0](); Assert.Equal(GameModeLifecycleState.Warmup, runtime.State.Lifecycle);
            timers[1](); Assert.Equal(GameModeLifecycleState.Live, runtime.State.Lifecycle);
        }
        finally { CaotaiCupGameModeRegistry.Unregister(provider); }
    }

    [Fact]
    public void Warmup_feature_reset_finishes_before_mode_scope_is_created_and_never_runs_late_from_console_queue()
    {
        CaotaiCupPracticeState.EnterSleep();
        var provider = new Provider("reset-order") { ResetWarmup = true };
        CaotaiCupGameModeRegistry.Register(provider);
        var queuedCommands = new List<string>();
        var resetCalls = 0;
        using var runtime = new GameModeRuntime(new ManagedCvarScope(), (_, _) => { }, queuedCommands.Add,
            () => "de_ancient", _ => { }, () =>
            {
                resetCalls++;
                queuedCommands.Add("restore_previous_feature_values");
            });
        try
        {
            Assert.True(runtime.SelectMode(provider.Descriptor.Id).Success);
            Assert.True(runtime.Start().Success);
            Assert.Equal(1, resetCalls); // 尚未执行任何排队的控制台命令。
            Assert.DoesNotContain("css_reset_plu", queuedCommands);
            Assert.True(queuedCommands.IndexOf("restore_previous_feature_values") < queuedCommands.IndexOf("mp_warmup_start"));
            Assert.False(runtime.Start().Success);
            Assert.Equal(1, resetCalls);
            Assert.True(runtime.Stop().Success);
            Assert.True(runtime.Start().Success);
            Assert.Equal(2, resetCalls);
        }
        finally { CaotaiCupGameModeRegistry.Unregister(provider); }
    }

    [Fact]
    public void Mode_options_are_validated_as_one_batch_and_only_change_the_selected_mode()
    {
        CaotaiCupPracticeState.EnterSleep();
        var mode = new Provider("options-test",
            [new("budget", GameModeCvarType.Integer, "7", "1"), new("count", GameModeCvarType.Integer, "2", "1")]);
        using var runtime = new GameModeRuntime(new ManagedCvarScope(), (_, _) => { }, _ => { }, () => "de_mirage", _ => { });
        CaotaiCupGameModeRegistry.Register(mode);
        try
        {
            Assert.True(runtime.SelectMode(mode.Descriptor.Id).Success);
            var valid = new Dictionary<string, string> { ["budget"] = "9", ["count"] = "3" };
            Assert.False(runtime.SetOverrides("other-mode", valid, webSource: false).Success);
            Assert.True(runtime.SetOverrides(mode.Descriptor.Id, valid, webSource: false).Success);
            var invalid = new Dictionary<string, string> { ["budget"] = "11", ["count"] = "0" };
            Assert.False(runtime.SetOverrides(mode.Descriptor.Id, invalid, webSource: false).Success);
            Assert.True(runtime.Start().Success);
            Assert.Equal("9", mode.LastStart!.Overrides["budget"]);
            Assert.Equal("3", mode.LastStart.Overrides["count"]);
        }
        finally { CaotaiCupGameModeRegistry.Unregister(mode); }
    }

    private sealed class Provider(string id, IReadOnlyList<GameModeCvarDefinition>? cvars = null) : ICaotaiCupGameModeProvider
    {
        public bool RejectWarmup { get; init; }
        public bool ResetWarmup { get; init; }
        public bool EndWarmupOnLive { get; init; }
        public GameModeDescriptor Descriptor { get; } = new(id, "测试模式", "Test", [], null, 15, cvars ?? []);
        public GameModeStartRequest? LastStart { get; private set; }
        public GameModeResult ValidateStart(GameModeStartRequest request, GameModeRuntimeContext context)
        {
            LastStart = request;
            return GameModeResult.Ok("ok");
        }
        public GameModeResult OnWarmupStarted(GameModeRuntimeContext context)
        {
            if (ResetWarmup) context.ExecuteServerCommand("css_reset_plu");
            return RejectWarmup ? GameModeResult.Fail("资源未就绪") : GameModeResult.Ok("ok");
        }
        public GameModeResult OnLiveStarted(GameModeRuntimeContext context)
        {
            if (EndWarmupOnLive) context.ExecuteServerCommand("mp_warmup_end");
            return GameModeResult.Ok("ok");
        }
        public GameModeResult OnStopped(GameModeRuntimeContext context) => GameModeResult.Ok("ok");
    }
}
