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
        public GameModeDescriptor Descriptor { get; } = new(id, id, "test", [], null, 15, [],
            ConfigFileName: id == "random" ? "default_competitive.cfg" : null);
        public int Validations, Warmups;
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
        public GameModeResult OnLiveStarted(GameModeRuntimeContext context) => GameModeResult.Ok("ok");
        public GameModeResult OnStopped(GameModeRuntimeContext context) => GameModeResult.Ok("ok");
    }

    private sealed class Harness : IDisposable
    {
        public readonly Mode Mode;
        public readonly Queue<(float Delay, Action Callback)> Timers = new();
        public readonly List<string> Commands = [];
        public readonly Dictionary<string, string> Values = new() { ["a"]="0", ["b"]="false", ["c"]="3", ["d"]="0" };
        public readonly GameModeRuntime Runtime;
        public Harness(string id = "chaos")
        {
            Mode = new(id);
            CaorenCupPracticeState.EnterSleep();
            CaorenCupGameModeRegistry.Register(Mode);
            Runtime = new GameModeRuntime(new ManagedCvarScope(), (delay, callback) => Timers.Enqueue((delay, callback)),
                Commands.Add, () => "de_ancient", _ => { });
            Runtime.LoadChaosBaseline = () => ChaosWarmupBaseline.Parse(["a 1", "b true", "c 3.0", "d 4"], name =>
                new ChaosWarmupBaseline.Variable(name == "b" ? ConVarType.Bool : ConVarType.Float32,
                    () => Values[name], value => Values[name] = value));
            Assert.True(Runtime.SelectMode(id).Success);
        }
        public void Step() => Timers.Dequeue().Callback();
        public void Dispose()
        {
            Runtime.Dispose();
            CaorenCupGameModeRegistry.Unregister(Mode);
        }
    }

    [Fact] public void Chaos_defers_validation_and_paces_changes_before_starting_the_actual_countdown()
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
        Assert.Empty(h.Commands);
        h.Step();
        Assert.Equal(new[] { "mp_warmup_start" }, h.Commands);
        Assert.Equal(1,h.Mode.Warmups);
        Assert.Equal(15f,h.Timers.Peek().Delay);
        h.Step();
        Assert.Equal(GameModeLifecycleState.Live, h.Runtime.State.Lifecycle);
    }

    [Fact] public void Random_leaves_the_player_command_before_running_the_preset_and_starts_the_full_countdown_after_setup()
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
        Assert.Empty(h.Commands);
        h.Step();
        Assert.Equal(new[] { "exec grass/default_competitive.cfg", "mp_warmup_start" }, h.Commands);
        Assert.Equal(1, h.Mode.Warmups);
        Assert.Equal(15f, h.Timers.Peek().Delay);
    }

    [Theory]
    [InlineData("chaos", false)] [InlineData("chaos", true)]
    [InlineData("random", false)] [InlineData("random", true)]
    public void Interrupted_setup_restores_its_own_partial_changes_and_old_timer_cannot_start_another_game(string modeId, bool mapEnd)
    {
        using var h = new Harness(modeId);
        h.Runtime.Start(); h.Step();
        h.Values["a"] = "9";
        if (mapEnd) h.Runtime.CancelPacedWarmupOnMapEnd(); else Assert.True(h.Runtime.Stop().Success);
        Assert.Equal("9",h.Values["a"]); Assert.Equal("false",h.Values["b"]);
        h.Runtime.Start();
        h.Step(); // pending callback from the first game
        Assert.Equal(1,h.Mode.Validations);
        Assert.Empty(h.Commands);
    }

    [Fact] public void Custom_cfg_still_executes_once_with_native_semantics_before_warmup()
    {
        using var h = new Harness(); h.Runtime.LoadChaosBaseline = () => null;
        Assert.True(h.Runtime.Start().Success); Assert.Empty(h.Commands);
        h.Step();
        Assert.Equal(new[] { "exec grass/default_common.cfg", "mp_warmup_start" }, h.Commands);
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

    private sealed class LocalIntroMode(List<string> steps) : ICaorenCupLocalGameModeProvider
    {
        public GameModeDescriptor Descriptor { get; } = new("local-intro-test", "local", "test", [], null, 15, []);
        public GameModeResult ValidateStart(GameModeStartRequest request, GameModeRuntimeContext context) => GameModeResult.Ok("ok");
        public GameModeResult OnWarmupStarted(GameModeRuntimeContext context) { steps.Add("local-warmup"); return GameModeResult.Ok("ok"); }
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
                { ApplySharedIntro = () => steps.Add("intro") };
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
        Assert.Empty(h.Commands);
    }

    [Fact] public void Partial_write_exception_rolls_back_and_does_not_start_engine_warmup()
    {
        using var h = new Harness();
        h.Runtime.LoadChaosBaseline = () => ChaosWarmupBaseline.Parse(["a 1","d 4"], name =>
            new ChaosWarmupBaseline.Variable(ConVarType.Int32, () => h.Values[name], value => {
                if (name == "d") throw new InvalidOperationException("unable to set d");
                h.Values[name] = value;
            }));
        h.Runtime.Start(); h.Step();
        Assert.Equal(GameModeLifecycleState.Error, h.Runtime.State.Lifecycle);
        Assert.Equal("0",h.Values["a"]); Assert.Empty(h.Commands);
    }
}
