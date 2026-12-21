using System.Runtime.CompilerServices;
using CaorenCup.Contracts;
using CaorenCup.Gamemodes.Random;
using CaorenCup.Core;
using CaorenCup.Features;
using CaorenCup.Gamemodes.Warmup;
using CaorenCup.Gamemodes.Deathmatch;
using CounterStrikeSharp.API;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

[Collection("Game mode state")]
public sealed class SourceTvQuotaTests
{
    private static string Route(string command)
    {
        List<string> sent = [];
        ModeBotCleanup.Route(command, sent.Add, () =>
        {
            sent.Add("remove-gameplay-bots");
            return true;
        }, () => sent.Add("zero-now"));
        return string.Join("; ", sent);
    }

    [Theory]
    [InlineData("bot_quota \"0\"")]
    [InlineData("bot_kick")]
    public void Round_end_callback_cannot_clear_twice_or_lower_quota_midway(string nested)
    {
        List<string> events = [];
        void Nested(string command) => ModeBotCleanup.Route(command, events.Add,
            () => throw new InvalidOperationException("Repeated cleanup"), () => Assert.Fail("Early zero"));
        ModeBotCleanup.Route("bot_quota 0", events.Add, () =>
        {
            events.Add("begin");
            Nested(nested);
            Nested("mp_warmup_end");
            events.Add("end");
            return true;
        }, () =>
        {
            events.Add("zero-now");
            Nested(nested); // A synchronous ConVar listener may re-enter too.
        });
        Assert.Equal(["begin", "mp_warmup_end", "end", "zero-now", "bot_quota 0"], events);
        Assert.Equal("remove-gameplay-bots; zero-now; bot_quota 0", Route(nested));
    }

    [Theory]
    [InlineData("read")]
    [InlineData("remaining")]
    [InlineData("quota")]
    public void Transient_startup_failure_does_not_escape_or_queue_an_unsafe_zero(string failure)
    {
        var warnings = new List<string>();
        var commands = new List<string>();
        int? Read() => failure == "read" ? throw new InvalidOperationException() : 9;
        void Attempt(string command) => ModeBotCleanup.Route(command, commands.Add,
            () => failure != "remaining", () => throw new InvalidOperationException());

        ModeBotCleanup.ApplyStartupPolicy(Read, Attempt, warnings.Add);
        Assert.Single(warnings);
        Assert.Empty(commands);
        ModeBotCleanup.ApplyStartupPolicy(() => 9,
            command => ModeBotCleanup.Route(command, commands.Add, () => true, () => commands.Add("zero-now")),
            warnings.Add);
        Assert.Equal(["zero-now", "bot_quota 0"], commands);
        Assert.Single(warnings);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(null)]
    public void Startup_does_not_touch_zero_or_unavailable_quota(int? quota)
    {
        ModeBotCleanup.ApplyStartupPolicy(() => quota,
            _ => Assert.Fail("Unexpected cleanup"), _ => Assert.Fail("Unexpected failure"));
    }

    [Fact]
    public void A_failed_waiting_reset_keeps_the_owner_available_for_a_guarded_retry()
    {
        var scope = new ManagedCvarScope();
        var waiting = WarmupPlugin.Mode;
        scope.Set("waiting:" + waiting.Id, "bot_quota", "0", "0", _ => { });
        var commands = new List<string>();
        bool cleared = false;
        void Execute(string command) => ModeBotCleanup.Route(command, commands.Add,
            () => cleared, () => commands.Add("zero-now"));
        Assert.Throws<InvalidOperationException>(() => WaitingModeSession.ResetManaged(scope, waiting, Execute));
        Assert.Empty(commands);
        Assert.Equal(1, scope.Count);
        cleared = true;
        WaitingModeSession.ResetManaged(scope, waiting, Execute);
        Assert.Equal(["zero-now", "bot_quota 0"], commands);
        Assert.Equal(0, scope.Count);
    }

    [Theory]
    [InlineData("remaining")]
    [InlineData("disconnect-failed")]
    [InlineData("quota-failed")]
    public void Failed_cleanup_does_not_queue_a_quota_change_or_disable_retry(string failure)
    {
        List<string> commands = [];
        bool Clear() => failure == "disconnect-failed" ? throw new InvalidOperationException() : failure != "remaining";
        void Zero()
        {
            Assert.Equal("quota-failed", failure);
            throw new InvalidOperationException();
        }
        Assert.Throws<InvalidOperationException>(() => ModeBotCleanup.Route("bot_kick", commands.Add, Clear, Zero));
        Assert.Empty(commands);
        Assert.Equal("remove-gameplay-bots; zero-now; bot_quota 0", Route("bot_quota 0"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(9)]
    public void An_empty_gameplay_roster_is_held_at_zero_before_a_queued_warmup_end(int quota)
    {
        List<string> queue = [];
        ModeBotCleanup.Route("mp_warmup_end", queue.Add, () => false, () => Assert.Fail("Unexpected change"));
        ModeBotCleanup.Route("bot_quota 0", queue.Add, () => true, () => quota = 0);
        Assert.Equal(0, quota);
        Assert.Equal(["mp_warmup_end", "bot_quota 0"], queue);
    }

    [Fact]
    public void Rollback_before_buffer_drain_restores_the_old_positive_quota_last()
    {
        string current = "9";
        var queue = new List<string>();
        var plan = ChaosWarmupBaseline.Parse(["bot_quota 0"], name =>
            ChaosWarmupBaseline.Bind(name, ConVarType.Int32, () => current,
                _ => Assert.Fail("Bypassed cleanup"),
                text => ModeBotCleanup.Route(text, queue.Add, () => true, () => current = "0")));
        Assert.NotNull(plan);
        Assert.True(plan.Advance());
        Assert.Equal("0", current);
        plan.Rollback();
        Assert.Equal(["bot_quota 0", "bot_quota 9"], queue);
    }

    [Theory]
    [InlineData(false, false, 3, false)]
    [InlineData(false, true, 1, false)]
    [InlineData(true, true, 1, false)]
    [InlineData(true, true, 2, false)]
    [InlineData(true, false, 1, false)]
    [InlineData(true, false, 2, true)]
    [InlineData(true, false, 3, true)]
    public void The_target_gate_never_selects_a_human_or_relay(bool bot, bool tv, int team, bool expected) =>
        Assert.Equal(expected, ModeBotCleanup.Eligible(bot, tv, team));

    [Theory]
    [InlineData("bot_kick ct")]
    [InlineData("bot_kick t")]
    [InlineData("bot_add_t")]
    [InlineData("bot_stop 1")]
    [InlineData("bot_quota_mode normal")]
    public void Other_commands_do_not_trigger_global_cleanup(string command)
    {
        Assert.Equal(command, Route(command));
    }

    [Theory]
    [InlineData("bot_quota 0", "remove-gameplay-bots; zero-now; bot_quota 0")]
    [InlineData("BOT_QUOTA 0", "remove-gameplay-bots; zero-now; bot_quota 0")]
    [InlineData("bot_quota \"0\"", "remove-gameplay-bots; zero-now; bot_quota 0")]
    [InlineData("  BoT_QuOtA\t\"0\"   ", "remove-gameplay-bots; zero-now; bot_quota 0")]
    [InlineData("bot_quota \"9\"", "bot_quota \"9\"")]
    [InlineData("bot_quota 9", "bot_quota 9")]
    [InlineData("bot_quota_mode normal", "bot_quota_mode normal")]
    [InlineData("bot_kick", "remove-gameplay-bots; zero-now; bot_quota 0")]
    [InlineData("tv_stoprecord", "tv_stoprecord")]
    [InlineData("mp_warmup_end", "mp_warmup_end")]
    public void Clears_only_the_zero_quota_and_preserves_other_commands(string command, string expected)
    {
        Assert.Equal(expected, Route(command));
    }

    [Theory]
    [InlineData("9", "0", true)]
    [InlineData("9", "9", true)]
    [InlineData("9", "4", false)]
    [InlineData("0", "0", false)]
    public void Paced_baseline_uses_ordered_clear_and_does_not_override_an_admin_change(
        string initial, string beforeRollback, bool restore)
    {
        string current = initial;
        List<string> queued = [];
        var plan = ChaosWarmupBaseline.Parse(["bot_quota 0"], name =>
            ChaosWarmupBaseline.Bind(name, ConVarType.Int32, () => current,
                _ => Assert.Fail("Native quota write could remove SourceTV"),
                text => queued.Add(Route(text))));
        Assert.NotNull(plan);
        Assert.True(plan.Advance());
        if (initial == "0") Assert.Empty(queued);
        else Assert.Equal("remove-gameplay-bots; zero-now; bot_quota 0", Assert.Single(queued));
        current = beforeRollback;
        int previous = queued.Count;
        plan.Rollback();
        Assert.Equal(previous + (restore ? 1 : 0), queued.Count);
        if (restore) Assert.Equal("bot_quota " + initial, queued.Last());
    }

    [Fact]
    public void Non_quota_baseline_remains_a_direct_write()
    {
        var current = "1";
        var plan = ChaosWarmupBaseline.Parse(["mp_freezetime 0"], name =>
            ChaosWarmupBaseline.Bind(name, ConVarType.Int32, () => current,
                value => current = value, _ => Assert.Fail("Unexpected command-buffer use")));
        Assert.NotNull(plan);
        Assert.True(plan.Advance());
        Assert.Equal("0", current);
        plan.Rollback();
        Assert.Equal("1", current);
    }

    [Theory]
    [InlineData("bot_quota 0")]
    [InlineData("BoT_QuOtA \"0\" // from server cfg")]
    [InlineData("\tbot_quota\t0  ")]
    public void Config_replay_and_scope_restoration_normalize_quoted_zero_before_guard(string line)
    {
        List<string> sent = [];
        void Send(string s) => sent.Add(Route(s));
        var layers = new ModeCvarLayers(Send)
        {
            Load = file => file == "default_common.cfg" ? [line] : ["bot_quota \"0\""],
            Read = _ => "0",
        };
        layers.Begin("default_warmup.cfg");
        layers.CaptureMapEnd();
        layers.Reapply();
        layers.FinishMapChange();
        layers.End();
        Assert.Equal(5, sent.Count);
        Assert.All(sent, c => Assert.Equal("remove-gameplay-bots; zero-now; bot_quota 0", c));
    }

    [Fact]
    public void All_shipped_zero_quota_paths_use_managed_not_native_execution()
    {
        foreach (var mode in new[] { "warmup", "deathmatch", "random", "chaos", "competitive", "practice", "infection" })
        {
            List<string> sent = [];
            var layers = new ModeCvarLayers(s => sent.Add(Route(s)))
            {
                Load = name => ModeCvarLayers.ReadConfig("absent_path", name),
            };
            layers.Begin("default_" + mode + ".cfg");
            layers.Reapply();
            layers.End();
            Assert.DoesNotContain(sent, s => s.StartsWith("exec ") || s == "bot_quota 0");
            Assert.Contains("remove-gameplay-bots; zero-now; bot_quota 0", sent);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Administrator_reset_drains_only_the_waiting_owner_and_does_not_repeat_the_quota_command(bool warmup)
    {
        var scope = new ManagedCvarScope();
        var descriptor = warmup ? WarmupPlugin.Mode : DeathmatchPlugin.Mode;
        scope.Set("waiting:" + descriptor.Id, "bot_quota", "0", "0", _ => { });
        scope.Set("unrelated", "sv_gravity", "200", "800", _ => { });
        List<string> commands = [];
        void Send(string c) => commands.Add(Route(c));
        WaitingModeSession.ResetManaged(scope, null, Send);
        Assert.Equal(2, scope.Count);
        WaitingModeSession.ResetManaged(scope, descriptor, Send);
        WaitingModeSession.ResetManaged(scope, descriptor, Send);
        Assert.Equal("remove-gameplay-bots; zero-now; bot_quota 0", Assert.Single(commands));
        Assert.Equal(1, scope.Count);
        scope.ResetOwner("unrelated", Send);
        Assert.Equal("sv_gravity 800", commands.Last());
    }

    [Theory]
    [InlineData("0")]
    [InlineData("9")]
    public void Warmup_to_random_and_back_clears_late_bots_before_zero_regardless_of_start_quota(string initialQuota)
    {
        CaorenCupPracticeState.EnterSleep();
        var waiting = (WarmupPlugin)RuntimeHelpers.GetUninitializedObject(typeof(WarmupPlugin));
        var random = new RandomGameModeProvider(() => GameModeResult.Ok("ready"), () => { }, () => { });
        var timers = new PriorityQueue<Action, float>();
        var queue = new Queue<string>();
        var history = new List<string>();
        string quota = "0";
        void Drain()
        {
            while (queue.TryDequeue(out var command))
            {
                if (command == "mp_warmup_end")
                    Assert.Equal("0", quota); // Engine refills live bots here if quota is positive.
                if (command.StartsWith("bot_quota ")) quota = command.Split(' ')[1];
                Assert.NotEqual("bot_kick", command);
            }
        }
        void Execute(string command) =>
            ModeBotCleanup.Route(command, queue.Enqueue, () =>
            {
                history.Add("clear:" + quota);
                return true;
            }, () => quota = "0");

        CaorenCupGameModeRegistry.Register(waiting);
        CaorenCupGameModeRegistry.Register(random);
        try
        {
            using var runtime = new GameModeRuntime(new ManagedCvarScope(), (delay, f) => timers.Enqueue(f, delay),
                Execute, () => "de_dust2", _ => { }) { LoadChaosBaseline = () => null };
            runtime.Layers.Load = file => ModeCvarLayers.ReadConfig("missing-installation", file);
            runtime.Layers.Read = key => key == "bot_quota" ? quota : null;
            runtime.StartDefaultWaitingMode();
            Drain();
            Assert.Equal("warmup", runtime.RunningWaitingMode?.Id);
            quota = initialQuota; // The host may already have bots in warmup.
            Assert.True(runtime.SelectMode("random").Success);
            Assert.True(runtime.Start().Success);
            Assert.Contains("mp_warmup_end", queue);
            Assert.Equal("0", quota);
            Drain();
            while (timers.TryDequeue(out var callback, out _))
            {
                callback();
                Drain();
            }
            Assert.Equal(GameModeLifecycleState.Live, runtime.State.Lifecycle);

            quota = "9"; // Gameplay bots added by the host while already live.
            history.Clear();
            Assert.True(runtime.Stop().Success);
            Assert.Equal("warmup", runtime.RunningWaitingMode?.Id);
            Assert.Equal("clear:9", history.First());
            Assert.Equal("0", quota);
            Assert.Contains("bot_quota 0", queue);
            Drain();
            Assert.Equal("0", quota);
        }
        finally
        {
            CaorenCupGameModeRegistry.Unregister(random);
            CaorenCupGameModeRegistry.Unregister(waiting);
        }
    }
}
