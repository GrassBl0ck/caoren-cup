using CaotaiCup.Contracts;
using CaotaiCup.Core;
using CaotaiCup.Features;
using CaotaiCup.Gamemodes.Deathmatch;
using CaotaiCup.Gamemodes.Random;
using CaotaiCup.Gamemodes.Rush;
using CaotaiCup.Gamemodes.Warmup;
using Xunit;

namespace CaotaiCup.GamePlugin.Tests;

[Collection("Game mode state")]
public sealed class ModeCvarLayerTests
{
    private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _commands = [];
    private readonly Queue<Action> _checks = new();
    private readonly List<string> _warnings = [];

    private void Execute(string command)
    {
        _commands.Add(command);
        var parts = command.Split(' ', 2);
        if (parts.Length == 2) _values[parts[0]] = parts[1];
    }

    private static string[] Shipped(string file) => ModeCvarLayers.ReadConfig("missing-installation", file);

    [Fact]
    public void Older_chaos_cfg_keeps_the_final_score_until_native_restart_and_preserves_host_choices()
    {
        var directory = Directory.CreateTempSubdirectory();
        const string file = "default_chaos.cfg";
        var path = Path.Combine(directory.FullName, file);
        try
        {
            File.WriteAllText(path, "mp_freezetime 13");
            var loaded = ModeCvarLayers.ReadConfig(directory.FullName, file);
            Assert.Contains("mp_freezetime 13", loaded);
            Assert.Contains("mp_match_end_restart 1", loaded.Select(line => line.Trim()));
            Assert.Contains("mp_endmatch_votenextmap 0", loaded.Select(line => line.Trim()));
            Assert.Equal("mp_freezetime 13", File.ReadAllText(path));
            File.WriteAllText(path, "mp_match_end_restart 0\nmp_endmatch_votenextmap 1");
            Assert.Equal(File.ReadAllLines(path), ModeCvarLayers.ReadConfig(directory.FullName, file));
        }
        finally
        {
            File.Delete(path);
            directory.Delete();
        }
    }

    private void Connect(ModeCvarLayers layers)
    {
        layers.Load = Shipped;
        layers.Read = key => _values.GetValueOrDefault(key);
        layers.AfterCommands = _checks.Enqueue;
        layers.Warn = _warnings.Add;
    }

    [Theory]
    [InlineData("competitive")]
    [InlineData("ability")]
    [InlineData("unbalanced")]
    [InlineData("random")]
    [InlineData("chaos")]
    [InlineData("duel")]
    [InlineData("infection")]
    [InlineData("rush")]
    [InlineData("deathmatch")]
    [InlineData("warmup")]
    [InlineData("practice")]
    public void Every_shipped_preset_starts_with_common_and_only_random_disables_voice(string id)
    {
        var layers = new ModeCvarLayers(Execute);
        Connect(layers);
        layers.Begin($"default_{id}.cfg");
        Assert.Equal("sv_cheats true", _commands.First());
        Assert.Equal("true", _values["sv_full_alltalk"]);
        Assert.Equal("true", _values["sv_talk_enemy_living"]);
        Assert.Equal("true", _values["sv_talk_enemy_dead"]);
        Assert.Equal(id == "random" ? "false" : "true", _values["sv_voiceenable"]);
        Assert.DoesNotContain(_commands, command => command.StartsWith("exec "));
        _checks.Dequeue()();
        Assert.Empty(_warnings);
    }

    [Theory]
    [InlineData("true", "0", "1")]
    [InlineData("false", "1", "0")]
    public void Native_round_reset_restores_effective_voice_without_unmuting_random(
        string before, string engineValue, string expected)
    {
        var layers = new ModeCvarLayers(Execute);
        Connect(layers);
        layers.Begin("default_random.cfg");
        _values["sv_full_alltalk"] = before;
        layers.CaptureRoundVoice();
        _values["sv_full_alltalk"] = engineValue;
        layers.RestoreRoundVoice();
        Assert.Equal(expected, _values["sv_full_alltalk"]);
        Assert.Equal("false", _values["sv_voiceenable"]);
        _values["sv_full_alltalk"] = "false";
        layers.CaptureRoundVoice();
        layers.End();
        layers.Begin("default_rush.cfg");
        layers.RestoreRoundVoice();
        Assert.Equal("true", _values["sv_full_alltalk"]);
        Assert.Equal("0", _values["bot_quota"]);
        Assert.Equal("0", _values["mp_randomspawn_los"]);
        Assert.Equal("0", _values["mp_randomspawn_dist"]);
    }

    [Fact]
    public void Random_to_waiting_discards_manual_changes_and_stale_checks_but_reports_real_mismatches()
    {
        var layers = new ModeCvarLayers(Execute);
        Connect(layers);
        _values["mp_buytime"] = "45";
        layers.Begin("default_random.cfg");
        _values["sv_gravity"] = "600";
        layers.CaptureMapEnd();
        layers.End();
        layers.Begin("default_warmup.cfg");
        Assert.Equal("true", _values["sv_voiceenable"]);
        Assert.Equal("800", _values["sv_gravity"]);
        Assert.Equal("20", _values["mp_buytime"]);
        _values["sv_cheats"] = "0";
        while (_checks.TryDequeue(out var check)) check();
        Assert.Contains("sv_cheats", Assert.Single(_warnings));
        Assert.Equal("0", _values["sv_cheats"]);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("false")]
    public void Server_owned_cheats_never_replay_a_disabled_snapshot(string disabled)
    {
        var layers = new ModeCvarLayers(Execute) { KeepCheatsEnabled = true };
        Connect(layers);
        layers.Load = file => file == "default_common.cfg"
            ? ["sv_gravity 800"] : ["SV_CHEATS 1", "sv_gravity 500"];
        _values["sv_cheats"] = disabled;
        layers.Begin("default_practice.cfg");
        _values["sv_cheats"] = disabled;
        _values["sv_gravity"] = "425";
        layers.CaptureMapEnd();
        layers.Reapply();
        layers.FinishMapChange();
        Assert.Equal("1", _values["sv_cheats"]);
        Assert.Equal("425", _values["sv_gravity"]);
        layers.End();
        Assert.Equal("800", _values["sv_gravity"]);
        Assert.Equal(["SV_CHEATS 1", "SV_CHEATS 1"],
            _commands.Where(c => c.StartsWith("sv_cheats ", StringComparison.OrdinalIgnoreCase)).ToArray());
    }

    [Fact]
    public void Server_owned_cheats_reject_a_conflicting_preset_before_execution()
    {
        var layers = new ModeCvarLayers(Execute) { KeepCheatsEnabled = true, Load = _ => ["sv_cheats false"] };
        Assert.Throws<InvalidDataException>(() => layers.Begin(null));
        Assert.Empty(_commands);
    }

    [Fact]
    public void Rejected_mode_reload_keeps_active_settings_and_does_not_queue_common_commands()
    {
        var layers = new ModeCvarLayers(Execute) { KeepCheatsEnabled = true };
        Connect(layers);
        layers.Begin("default_deathmatch.cfg");
        var preset = layers.ModePreset.ToArray();
        layers.CaptureMapEnd();
        _commands.Clear();
        layers.Load = file => file == "default_deathmatch.cfg" ? ["SV_CHEATS 0"] : Shipped(file);

        Assert.Throws<InvalidDataException>(() => layers.Reapply());
        Assert.Empty(_commands);
        Assert.Equal(preset, layers.ModePreset.ToArray());
        Assert.Equal("31536000", _values["mp_buytime"]);

        layers.Load = Shipped;
        layers.Reapply();
        layers.FinishMapChange();
        Assert.Equal("31536000", _values["mp_buytime"]);
        Assert.Equal("true", _values["sv_cheats"]);
        while (_checks.TryDequeue(out var check)) check();
        Assert.Empty(_warnings);
    }

    [Fact]
    public void Paced_warmup_fills_missing_official_intro_and_backup_fields_but_not_custom_files()
    {
        var current = Shipped("default_common.cfg").Select(line => line.Trim())
            .Where(line => line.Length > 0 && !line.StartsWith("//")).ToArray();
        var legacy = current.Where(line => !CommonTeamIntro.IsSetting(line.Split(' ')[0])).ToArray();

        Assert.Equal(current, ChaosWarmupBaseline.ShippedCommands(legacy));
        Assert.Equal(current, ChaosWarmupBaseline.ShippedCommands(current.SkipLast(3)));
        Assert.Equal(current, ChaosWarmupBaseline.ShippedCommands(legacy.SkipLast(3)));
        Assert.Null(ChaosWarmupBaseline.ShippedCommands(legacy.Append("mp_team_intro_time 4")));
    }

    private sealed class Waiting(GameModeDescriptor descriptor) : ICaotaiCupWaitingModeProvider
    {
        public GameModeDescriptor Descriptor => descriptor;
        public GameModeResult ValidateStart(GameModeStartRequest request, GameModeRuntimeContext context) => GameModeResult.Ok("ready");
        public GameModeResult OnWarmupStarted(GameModeRuntimeContext context) => throw new NotSupportedException();
        public GameModeResult OnLiveStarted(GameModeRuntimeContext context)
        {
            context.ExecuteServerCommand("sv_gravity 700");
            return GameModeResult.Ok("active");
        }
        public GameModeResult OnStopped(GameModeRuntimeContext context) => GameModeResult.Ok("stopped");
    }

    [Fact]
    public void Waiting_map_change_replays_manual_values_last_but_switching_modes_does_not()
    {
        CaotaiCupPracticeState.EnterSleep();
        var deathmatch = new Waiting(DeathmatchPlugin.Mode);
        var warmup = new Waiting(WarmupPlugin.Mode);
        CaotaiCupGameModeRegistry.Register(deathmatch);
        CaotaiCupGameModeRegistry.Register(warmup);
        try
        {
            using var runtime = new GameModeRuntime(new ManagedCvarScope(), (_, _) => { }, Execute, () => "de_nuke", _ => { });
            Connect(runtime.Layers);
            runtime.StartDefaultWaitingMode();
            Assert.Equal("deathmatch", runtime.RunningWaitingMode?.Id);
            Assert.Equal("700", _values["sv_gravity"]);
            Assert.Equal("2", _values["sv_infinite_ammo"]);
            _values["sv_gravity"] = "425.5";
            _values["sv_cheats"] = "false";
            _values["mp_buytime"] = "120";
            runtime.OnMapEnd();
            _values.Clear();
            runtime.OnMapStart();
            Assert.Equal("425.5", _values["sv_gravity"]);
            Assert.Equal("false", _values["sv_cheats"]);
            Assert.Equal("120", _values["mp_buytime"]);
            Assert.Equal("true", _values["sv_full_alltalk"]);
            Assert.True(runtime.SelectMode("warmup").Success);
            Assert.Equal("700", _values["sv_gravity"]);
            Assert.Equal("true", _values["sv_cheats"]);
            Assert.Equal("0", _values["sv_infinite_ammo"]);
            Assert.Equal("300", _values["mp_warmuptime"]);
        }
        finally
        {
            CaotaiCupGameModeRegistry.Unregister(warmup);
            CaotaiCupGameModeRegistry.Unregister(deathmatch);
        }
    }

    [Fact]
    public void Selecting_random_does_not_mute_waiting_and_stopping_it_restores_voice()
    {
        CaotaiCupPracticeState.EnterSleep();
        var waiting = new Waiting(WarmupPlugin.Mode);
        var random = new RandomGameModeProvider(() => GameModeResult.Ok("ready"), () => { }, () => { });
        var timers = new PriorityQueue<Action, float>();
        CaotaiCupGameModeRegistry.Register(waiting);
        CaotaiCupGameModeRegistry.Register(random);
        try
        {
            using var runtime = new GameModeRuntime(new ManagedCvarScope(), (delay, callback) => timers.Enqueue(callback, delay),
                Execute, () => "de_nuke", _ => { }) { LoadChaosBaseline = () => null };
            Connect(runtime.Layers);
            runtime.StartDefaultWaitingMode();
            Assert.True(runtime.SelectMode("random").Success);
            Assert.Equal("true", _values["sv_voiceenable"]);
            Assert.True(runtime.Start().Success);
            while (timers.TryDequeue(out var callback, out _)) callback();
            Assert.Equal(GameModeLifecycleState.Live, runtime.State.Lifecycle);
            Assert.Equal("false", _values["sv_voiceenable"]);
            Assert.True(runtime.Stop().Success);
            Assert.Equal("warmup", runtime.RunningWaitingMode?.Id);
            Assert.Equal("true", _values["sv_voiceenable"]);
            while (_checks.TryDequeue(out var check)) check();
            Assert.Empty(_warnings);
        }
        finally
        {
            CaotaiCupGameModeRegistry.Unregister(random);
            CaotaiCupGameModeRegistry.Unregister(waiting);
        }
    }

    [Fact]
    public void Rush_required_map_reapplies_common_then_mode_then_explicit_overrides()
    {
        var rush = new RushGameModeProvider();
        CaotaiCupGameModeRegistry.Register(rush);
        var map = "de_nuke";
        try
        {
            using var runtime = new GameModeRuntime(new ManagedCvarScope(), (_, _) => { }, Execute, () => map, _ => { });
            Connect(runtime.Layers);
            runtime.Layers.Load = file => file == "default_rush.cfg"
                ? ["mp_freezetime 8", "mp_maxrounds 18"] : Shipped(file);
            Assert.True(runtime.SelectMode("rush").Success);
            Assert.True(runtime.SetOverride("mp_freezetime", "5", false).Success);
            Assert.True(runtime.Start().Success);
            runtime.OnMapEnd();
            map = RushModePlan.MapName;
            _commands.Clear();
            _values.Clear();
            runtime.OnMapStart();
            Assert.Equal("true", _values["sv_cheats"]);
            Assert.Equal("18", _values["mp_maxrounds"]);
            Assert.Equal(18, rush.RoundLimit(runtime.State));
            Assert.Equal(27, rush.RoundLimit(runtime.State with
            {
                CvarOverrides = new Dictionary<string, string> { ["mp_maxrounds"] = "27" }
            }));
            Assert.Equal("5", _values["mp_freezetime"]);
            Assert.True(_commands.IndexOf("mp_freezetime 8") < _commands.IndexOf("mp_freezetime 5"));
            Assert.DoesNotContain("exec gamemode_rush.cfg", _commands);
        }
        finally { CaotaiCupGameModeRegistry.Unregister(rush); }
    }

    [Theory]
    [InlineData("0", "1")]
    [InlineData("1", "2")]
    public void Rush_restores_the_original_engine_mode_before_waiting(string type, string mode)
    {
        _values["game_type"] = type;
        _values["game_mode"] = mode;
        var layers = new ModeCvarLayers(Execute);
        Connect(layers);
        layers.Begin("default_rush.cfg");
        Assert.Equal("0", _values["game_type"]);
        Assert.Equal("6", _values["game_mode"]);
        layers.Reapply();
        layers.End();
        layers.Begin("default_warmup.cfg");
        Assert.Equal(type, _values["game_type"]);
        Assert.Equal(mode, _values["game_mode"]);
    }

    [Fact]
    public void Manual_economy_edits_do_not_return_when_switching_back_to_waiting()
    {
        var layers = new ModeCvarLayers(Execute);
        Connect(layers);
        layers.Begin("default_warmup.cfg");
        foreach (var name in new[] { "mp_startmoney", "mp_buytime", "mp_freezetime", "mp_maxrounds", "mp_buy_anywhere" })
            _values[name] = "1";
        layers.End();
        layers.Begin("default_competitive.cfg");
        Assert.Equal("800", _values["mp_startmoney"]);
        Assert.Equal("0", _values["mp_buy_anywhere"]);
        layers.End();
        layers.Begin("default_warmup.cfg");
        Assert.Equal("800", _values["mp_startmoney"]);
        Assert.Equal("20", _values["mp_buytime"]);
        Assert.Equal("15", _values["mp_freezetime"]);
        Assert.Equal("24", _values["mp_maxrounds"]);
        Assert.Equal("0", _values["mp_buy_anywhere"]);
    }

    [Fact]
    public void Hosted_practice_resets_only_its_own_settings_before_waiting_resumes()
    {
        var owner = new object();
        using var runtime = new GameModeRuntime(new ManagedCvarScope(), (_, _) => { }, Execute, () => "de_nuke", _ => { });
        Connect(runtime.Layers);
        _values["sv_showimpacts"] = "0";
        Assert.False(runtime.ApplyHostedPreset("practice"));
        Assert.True(CaotaiCupMatchAuthority.TryAcquire(owner));
        try
        {
            Assert.False(runtime.ApplyHostedPreset("../unknown"));
            Assert.True(runtime.ApplyHostedPreset("practice"));
            Assert.Equal("1", _values["sv_showimpacts"]);
            Assert.Equal("true", _values["sv_cheats"]);
        }
        finally { CaotaiCupMatchAuthority.Release(owner); }
        runtime.ResumeWaitingAfterHostedMatch(null);
        Assert.Equal("0", _values["sv_showimpacts"]);
    }
}
