using CaorenCup.Contracts;
using CaorenCup.Core;
using CaorenCup.Features;
using CounterStrikeSharp.API;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

[Collection("Game mode state")]
public sealed class ChaosWarmupStartupTests
{
    private sealed class Mode(string id) : ICaorenCupGameModeProvider
    {
        public GameModeDescriptor Descriptor { get; } = new(id, id, "test", [], null, GameModeDefaults.WarmupSeconds,
            id switch
            {
                "random" => [new("mp_match_can_clinch", GameModeCvarType.Boolean, "0")],
                "competitive" => [new("mp_roundtime_defuse", GameModeCvarType.Decimal, "1.92")],
                _ => []
            },
            ConfigFileName: id is "random" or "competitive" ? "default_competitive.cfg" : null);
        public int Validations, Warmups, LiveStarts;
        public GameModeResult ValidateStart(GameModeStartRequest request, GameModeRuntimeContext context)
        {
            Validations++;
            return GameModeResult.Ok("ok");
        }
        public GameModeResult OnWarmupStarted(GameModeRuntimeContext context)
        {
            Warmups++;
            return GameModeResult.Ok("ok");
        }
        public GameModeResult OnLiveStarted(GameModeRuntimeContext context)
        {
            LiveStarts++;
            return GameModeResult.Ok("ok");
        }
        public GameModeResult OnStopped(GameModeRuntimeContext context) => GameModeResult.Ok("ok");
    }

    private sealed class Harness : IDisposable
    {
        public readonly Mode Mode;
        public readonly PriorityQueue<Action, (float At, int Order)> Timers = new();
        public readonly List<string> Commands = [];
        public readonly List<string> Announcements = [];
        public readonly Dictionary<string, string> NativeValues = [];
        public readonly Dictionary<string, string> Values = new() { ["a"]="0", ["b"]="false", ["c"]="3", ["d"]="0" };
        public readonly GameModeRuntime Runtime;
        private float _time;
        private int _timerOrder;
        private bool _nativePresetQueued;
        public Harness(string id = "chaos", bool verifyCvars = false, bool deferPreset = false, bool nextFrame = false)
        {
            Mode = new(id);
            CaorenCupPracticeState.EnterSleep();
            CaorenCupGameModeRegistry.Register(Mode);
            Runtime = new GameModeRuntime(new ManagedCvarScope(),
                (delay, callback) => Timers.Enqueue(callback, (_time + delay, _timerOrder++)),
                command =>
                {
                    Commands.Add(command);
                    if (deferPreset && command == "exec grass/default_competitive.cfg")
                        _nativePresetQueued = true;
                    var split = command.IndexOf(' ');
                    if (split > 0) NativeValues[command[..split]] = command[(split + 1)..];
                }, () => "de_ancient", Announcements.Add)
            {
                ReadWarmupCvar = verifyCvars ? name => NativeValues.GetValueOrDefault(name) : null,
                AfterNativePreset = nextFrame ? action => Timers.Enqueue(action, (_time + .1f, _timerOrder++)) : null
            };
            Runtime.LoadChaosBaseline = () => ChaosWarmupBaseline.Parse(["a 1", "b true", "c 3.0", "d 4"], name =>
                new ChaosWarmupBaseline.Variable(name == "b" ? ConVarType.Bool : ConVarType.Float32,
                    () => Values[name], value => Values[name] = value));
            Assert.True(Runtime.SelectMode(id).Success);
        }
        public void Step()
        {
            Assert.True(Timers.TryDequeue(out var callback, out var priority));
            _time = priority.At;
            callback();
            FlushNativePreset();
        }

        public void FlushNativePreset()
        {
            // Native exec can append its contents after the commands queued by this timer.
            if (_nativePresetQueued)
            {
                NativeValues["mp_match_can_clinch"] = "1";
                NativeValues["mp_roundtime_defuse"] = "1.9167";
                _nativePresetQueued = false;
            }
        }
        public float NextDeadline
        {
            get
            {
                Assert.True(Timers.TryPeek(out _, out var priority));
                return priority.At;
            }
        }
        public void Dispose()
        {
            Runtime.Dispose();
            CaorenCupGameModeRegistry.Unregister(Mode);
        }
    }

    [Fact] public void Chaos_prepares_in_batches_during_the_same_twenty_second_warmup()
    {
        using var h = new Harness();
        Assert.True(h.Runtime.Start().Success);
        Assert.False(h.Runtime.Start().Success);
        Assert.Equal(0,h.Mode.Validations);
        h.Step();
        Assert.Equal(1,h.Mode.Validations);
        Assert.Equal("1",h.Values["a"]); Assert.Equal("true",h.Values["b"]); Assert.Equal("0",h.Values["d"]);
        h.Step();
        Assert.Equal("3",h.Values["c"]); Assert.Equal("4",h.Values["d"]);
        Assert.Contains("mp_warmup_start", h.Commands);
        Assert.DoesNotContain(h.Commands, command => command.StartsWith("mp_backup_round_file "));
        h.Step();
        Assert.Single(h.Commands, command => command == "mp_warmup_start");
        Assert.Contains(h.Commands, command => command.StartsWith("mp_backup_round_file caoren_backup_"));
        Assert.Equal(1,h.Mode.Warmups);
        Assert.Equal(20f, h.NextDeadline);
        h.Step();
        Assert.Equal(GameModeLifecycleState.Live, h.Runtime.State.Lifecycle);
    }

    [Fact] public void Random_leaves_chat_dispatch_before_running_its_preset_during_warmup()
    {
        using var h = new Harness("random");
        Assert.True(h.Runtime.Start().Success);
        Assert.Empty(h.Commands);
        Assert.Equal(0, h.Mode.Validations);
        Assert.Equal(0, h.Mode.Warmups);
        Assert.False(h.Runtime.Start().Success);

        h.Step();
        h.Step();
        Assert.Equal("4", h.Values["d"]);
        Assert.DoesNotContain("exec grass/default_competitive.cfg", h.Commands);
        h.Step();
        Assert.Single(h.Commands, command => command == "exec grass/default_competitive.cfg");
        Assert.True(h.Commands.IndexOf("mp_warmup_start") < h.Commands.IndexOf("exec grass/default_competitive.cfg"));
        Assert.Equal(0, h.Mode.Warmups);
        h.Step();
        Assert.Equal(1, h.Mode.Warmups);
        Assert.Equal(20f, h.NextDeadline);
    }

    [Fact] public void Random_applies_its_fixed_cvars_after_queued_competitive_preset_contents()
    {
        using var h = new Harness("random", verifyCvars: true, deferPreset: true);
        Assert.True(h.Runtime.Start().Success);
        while (h.NextDeadline < GameModeDefaults.WarmupSeconds) h.Step();

        Assert.Equal("0", h.NativeValues["mp_match_can_clinch"]);
        h.Step();
        Assert.Equal(GameModeLifecycleState.Live, h.Runtime.State.Lifecycle);
        Assert.Equal(1, h.Mode.LiveStarts);
    }

    [Fact] public void Competitive_waits_for_the_native_preset_without_losing_the_manual_deadline()
    {
        using var h = new Harness("competitive", verifyCvars: true, deferPreset: true, nextFrame: true);
        Assert.True(h.Runtime.Start(warmupSeconds: 7).Success);
        h.FlushNativePreset();
        Assert.Equal("1.9167", h.NativeValues["mp_roundtime_defuse"]);
        Assert.Equal(0, h.Mode.Warmups);

        h.Step();
        Assert.Equal("1.92", h.NativeValues["mp_roundtime_defuse"]);
        Assert.Equal(7f, h.NextDeadline);
        h.Step();

        Assert.Equal(GameModeLifecycleState.Live, h.Runtime.State.Lifecycle);
        Assert.Equal(1, h.Mode.LiveStarts);
    }

    [Fact] public void A_failed_cvar_readback_keeps_the_match_from_going_live_at_the_manual_deadline()
    {
        using var h = new Harness(verifyCvars: true);
        Assert.True(h.Runtime.Start(warmupSeconds: 9).Success);
        h.Step(); h.Step(); h.Step();
        Assert.Equal(9f, h.NextDeadline);
        Assert.Equal("9", h.NativeValues["mp_warmuptime"]);
        h.NativeValues["mp_warmuptime"] = "15";
        h.Step();
        Assert.Equal(GameModeLifecycleState.Error, h.Runtime.State.Lifecycle);
        Assert.Equal(0, h.Mode.LiveStarts);
        Assert.Contains(h.Announcements, line => line.Contains("mp_warmuptime 未生效"));
    }

    [Fact] public void Setup_not_finished_at_the_deadline_is_cancelled_and_rolled_back()
    {
        using var h = new Harness();
        var names = Enumerable.Range(0, 24).Select(i => $"cvar_{i}").ToArray();
        foreach (var name in names) h.Values[name] = "0";
        h.Runtime.LoadChaosBaseline = () => ChaosWarmupBaseline.Parse(names.Select(name => $"{name} 1"),
            name => new ChaosWarmupBaseline.Variable(ConVarType.Int32, () => h.Values[name], value => h.Values[name] = value));

        Assert.True(h.Runtime.Start(warmupSeconds: 1).Success);
        while (h.Timers.Count > 0) h.Step();

        Assert.Equal(GameModeLifecycleState.Error, h.Runtime.State.Lifecycle);
        Assert.Equal(0, h.Mode.LiveStarts);
        Assert.All(names, name => Assert.Equal("0", h.Values[name]));
        Assert.Contains(h.Announcements, line => line.Contains("准备尚未完成"));
    }

    [Theory]
    [InlineData("chaos", false)] [InlineData("chaos", true)]
    [InlineData("random", false)] [InlineData("random", true)]
    public void Interrupted_setup_restores_its_own_partial_changes_and_old_timer_cannot_start_another_game(string modeId, bool mapEnd)
    {
        using var h = new Harness(modeId);
        h.Runtime.Start(); h.Step();
        h.Values["a"] = "9";
        if (mapEnd)
        {
            h.Runtime.InterruptWarmupOnMapEnd();
            Assert.Equal(modeId, h.Runtime.State.ModeId);
            Assert.Null(h.Runtime.State.MatchId);
        }
        else Assert.True(h.Runtime.Stop().Success);
        Assert.Equal("9",h.Values["a"]); Assert.Equal("false",h.Values["b"]);
        h.Runtime.Start();
        var commandCount = h.Commands.Count;
        h.Step(); // pending callback from the first game
        Assert.Equal(1,h.Mode.Validations);
        Assert.Equal(commandCount, h.Commands.Count);
    }

    [Fact] public void Custom_cfg_still_executes_once_with_native_semantics_during_warmup()
    {
        using var h = new Harness(); h.Runtime.LoadChaosBaseline = () => null;
        Assert.True(h.Runtime.Start().Success); Assert.Empty(h.Commands);
        h.Step();
        Assert.Single(h.Commands, command => command == "exec grass/default_common.cfg");
        Assert.True(h.Commands.IndexOf("mp_warmup_start") < h.Commands.IndexOf("exec grass/default_common.cfg"));
        Assert.False(ChaosWarmupBaseline.IsShippedFile(["exec local-server-overrides.cfg"]));
        Assert.False(ChaosWarmupBaseline.IsShippedFile(["sv_gravity 600"]));
    }

    [Fact] public void Shipped_baseline_recognizes_both_official_versions_but_not_an_edited_one()
    {
        using var file = typeof(GameModeRuntime).Assembly.GetManifestResourceStream("CaorenCup.Core.DefaultCommon")!;
        using var reader = new StreamReader(file);
        string[] commands = reader.ReadToEnd().Split('\n').Select(line => line.Trim())
            .Where(line => line.Length > 0 && !line.StartsWith("//")).ToArray();
        Assert.True(ChaosWarmupBaseline.IsShippedFile(commands));
        Assert.True(ChaosWarmupBaseline.IsShippedFile(commands.SkipLast(3)));
        Assert.Equal(new[] { ("mp_team_intro_type", "none"), ("mp_team_intro_time", "0") },
            CommonTeamIntro.FromConfig(commands));
        var legacy = commands.Where(line => !CommonTeamIntro.IsSetting(line.Split(' ')[0])).ToArray();
        Assert.True(ChaosWarmupBaseline.IsShippedFile(legacy));
        Assert.True(ChaosWarmupBaseline.IsShippedFile(legacy.SkipLast(3)));
        Assert.False(ChaosWarmupBaseline.IsShippedFile(commands.Select(line =>
            line == "mp_team_intro_type none" ? "mp_team_intro_type normal" : line)));
        Assert.False(ChaosWarmupBaseline.IsShippedFile(commands.Append("exec local.cfg")));
        Assert.False(ChaosWarmupBaseline.IsShippedFile(commands.Select(line => line == "sv_gravity 800" ? "sv_gravity 400" : line)));
    }

    private sealed class BufferedWaitingMode : ICaorenCupWaitingModeProvider
    {
        public GameModeDescriptor Descriptor { get; } = new("deathmatch", "waiting", "test", [], null, 0, [])
            { WaitingOnly = true };
        public GameModeResult ValidateStart(GameModeStartRequest request, GameModeRuntimeContext context) => GameModeResult.Ok("ok");
        public GameModeResult OnWarmupStarted(GameModeRuntimeContext context) => GameModeResult.Ok("ok");
        public GameModeResult OnLiveStarted(GameModeRuntimeContext context) => GameModeResult.Ok("ok");
        public GameModeResult OnStopped(GameModeRuntimeContext context)
        {
            context.ExecuteServerCommand("mp_ignore_round_win_conditions 0");
            return GameModeResult.Ok("ok");
        }
    }

    [Fact]
    public void Local_mode_takes_the_cvar_snapshot_after_waiting_mode_restore_commands_drain()
    {
        CaorenCupPracticeState.EnterSleep();
        var commands = new List<string>();
        var startupReads = new List<string>();
        string nativeWinRules = "1";
        Action? afterNativeCommands = null;
        var waiting = new BufferedWaitingMode();
        var mode = new LocalIntroMode(new List<string>(), () => startupReads.Add(nativeWinRules));
        CaorenCupGameModeRegistry.Register(waiting);
        CaorenCupGameModeRegistry.Register(mode);
        try
        {
            using var runtime = new GameModeRuntime(new ManagedCvarScope(), (_, _) => { }, commands.Add,
                () => "de_dust2", _ => { })
                { AfterNativePreset = action => afterNativeCommands = action };
            runtime.StartDefaultWaitingMode();
            Assert.Equal("deathmatch", runtime.RunningWaitingMode?.Id);
            Assert.True(runtime.SelectMode(mode.Descriptor.Id).Success);
            Assert.True(runtime.Start().Success);
            Assert.Contains("mp_ignore_round_win_conditions 0", commands);
            Assert.Empty(startupReads); // The old command is queued, but the native value is still 1.

            nativeWinRules = "0"; // Simulate the native command buffer drain.
            Assert.NotNull(afterNativeCommands);
            afterNativeCommands();
            Assert.Equal(["0"], startupReads);
            Assert.DoesNotContain("exec grass/default_common.cfg", commands);
        }
        finally
        {
            CaorenCupGameModeRegistry.Unregister(mode);
            CaorenCupGameModeRegistry.Unregister(waiting);
        }
    }

    private sealed class LocalIntroMode(List<string> steps, Action? readSettings = null) : ICaorenCupLocalGameModeProvider
    {
        public GameModeDescriptor Descriptor { get; } = new("local-intro-test", "local", "test", [], null, 15, []);
        public GameModeResult ValidateStart(GameModeStartRequest request, GameModeRuntimeContext context) => GameModeResult.Ok("ok");
        public GameModeResult OnWarmupStarted(GameModeRuntimeContext context)
        {
            readSettings?.Invoke();
            steps.Add("local-warmup");
            return GameModeResult.Ok("ok");
        }
        public GameModeResult OnLiveStarted(GameModeRuntimeContext context) => GameModeResult.Ok("ok");
        public GameModeResult OnStopped(GameModeRuntimeContext context) => GameModeResult.Ok("ok");
        public void HandleCommand(IReadOnlyList<string> args, ActiveGameModeState state, Action<string> reply) { }
    }

    [Fact] public void Locally_managed_warmup_inherits_only_the_shared_presentation()
    {
        CaorenCupPracticeState.EnterSleep();
        var steps = new List<string>();
        var mode = new LocalIntroMode(steps);
        CaorenCupGameModeRegistry.Register(mode);
        try
        {
            using var runtime = new GameModeRuntime(new ManagedCvarScope(), (_, _) => {}, steps.Add, () => "de_ancient", _ => {})
                {
                    ApplySharedIntro = () => steps.Add("intro"),
                    AfterNativePreset = _ => throw new InvalidOperationException("No waiting mode or native preset was queued.")
                };
            Assert.True(runtime.SelectMode(mode.Descriptor.Id).Success);
            Assert.True(runtime.Start().Success);
            Assert.Equal(new[] { "intro", "local-warmup" }, steps);
        }
        finally { CaorenCupGameModeRegistry.Unregister(mode); }
    }

    [Fact] public void Unregistering_the_provider_cancels_the_setup()
    {
        using var h = new Harness();
        h.Runtime.Start(); h.Step();
        CaorenCupGameModeRegistry.Unregister(h.Mode);
        h.Step();
        Assert.Equal(GameModeLifecycleState.Error, h.Runtime.State.Lifecycle);
        Assert.Equal("0",h.Values["a"]);
        Assert.DoesNotContain("mp_warmup_end", h.Commands);
        Assert.Equal(0, h.Mode.LiveStarts);
    }

    [Fact] public void Partial_write_exception_rolls_back_without_going_live()
    {
        using var h = new Harness();
        h.Runtime.LoadChaosBaseline = () => ChaosWarmupBaseline.Parse(["a 1","d 4"], name =>
            new ChaosWarmupBaseline.Variable(ConVarType.Int32, () => h.Values[name], value => {
                if (name == "d") throw new InvalidOperationException("unable to set d");
                h.Values[name] = value;
            }));
        h.Runtime.Start(); h.Step();
        Assert.Equal(GameModeLifecycleState.Error, h.Runtime.State.Lifecycle);
        Assert.Equal("0",h.Values["a"]);
        Assert.DoesNotContain("mp_warmup_end", h.Commands);
        Assert.Equal(0, h.Mode.LiveStarts);
    }
}
