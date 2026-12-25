using CaorenCup.Contracts;
using CaorenCup.Core;
using CaorenCup.Features;
using CaorenCup.Gamemodes.Chaos;
using CaorenCup.Gamemodes.Random;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

[Collection("Game mode state")]
public sealed class EntertainmentSettingsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("caoren-entertainment-").FullName;
    private readonly RandomGameModeProvider _random = new(() => GameModeResult.Ok("ok"), () => { }, () => { });
    private readonly ChaosPlugin _chaos;
    private readonly List<string> _notices = [];
    private readonly Queue<Action> _timers = new();
    private string OwnerPath => Path.Combine(_root, "chaos-settings.json");

    public EntertainmentSettingsTests()
    {
        CaorenCupPracticeState.EnterSleep();
        // BasePlugin registers native listeners in its constructor; exercise just the real options provider offline.
        _chaos = (ChaosPlugin)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(ChaosPlugin));
        _chaos.ModulePath = Path.Combine(_root, "Chaos.dll");
        CaorenCupGameModeRegistry.Register(_random);
        CaorenCupGameModeRegistry.Register(_chaos);
    }

    private GameModeRuntime Open(string server = "first", Action<Action>? dispatch = null,
        Action<FileStream>? flush = null, int deadlineMs = 12000) => new(new ManagedCvarScope(),
        (_, callback) => _timers.Enqueue(callback), _ => { }, () => "de_dust2", _ => { })
    {
        EntertainmentDirectory = Path.Combine(_root, server),
        DispatchSettings = dispatch ?? (action => action()),
        FlushSettings = flush ?? (stream => stream.Flush(true)),
        SettingsTimeout = TimeSpan.FromMilliseconds(deadlineMs),
        LogWarmup = _logs.Add,
        AnnounceSettings = message =>
        {
            if (_breakNotice) throw new InvalidOperationException("notice unavailable");
            _notices.Add(message);
        },
        LoadChaosBaseline = () => null
    };

    private readonly List<string> _logs = [];
    private bool _breakNotice;
    private static Task<GameModeResult> Done(GameModeResult result) => result.Completion ?? Task.FromResult(result);

    [Fact]
    public async Task Game_edits_and_client_patches_survive_map_cancel_restart_and_feed_game_start()
    {
        using (var first = Open())
        {
            Assert.True(first.SelectMode("random").Success);
            Assert.True((await Done(first.SetOverride("css_random_freeze", "55", false))).Success);
            Assert.True((await Done(first.SetPreparation(new Dictionary<string, string>
                { ["css_random_income"] = "8", ["css_random_cards"] = "ant.quick_dash.extra_jump" }, null))).Success);
            Assert.Equal(2, _notices.Count);
            first.OnMapEnd();
            first.OnMapStart();
            Assert.Equal("55", first.State.CvarOverrides!["css_random_freeze"]);
            Assert.True(first.Stop().Success);
            Assert.Null(first.State.ModeId);
            Assert.Equal("8", first.ReadEntertainment().Modes["random"]["css_random_income"]);
            Assert.True(first.SelectMode("chaos").Success);
            Assert.True((await Done(first.SetOverride("css_chaos_interval", "4", false))).Success);
        }

        using var second = Open("second");
        Assert.Equal("4", second.ReadEntertainment().Modes["random"]["css_random_income"]);
        using var restarted = Open();
        Assert.True(restarted.SelectMode("random").Success);
        Assert.Equal(9, restarted.State.CvarOverrides!.Count);
        Assert.True(restarted.Start().Success);
        _timers.Dequeue()();
        Assert.Equal(8, _random.Configuration.Economy.RoundCoupons);
        Assert.Equal(55, _random.Configuration.Economy.FreezeSeconds);
        Assert.Equal(68, _random.Configuration.Disabled.Count);
        Assert.False(CaorenCupCorePlugin.ResetModeSettings(restarted, "random", 1, true).Success);
        Assert.False(restarted.SetOverride("css_random_income", "1", false).Success);
        Assert.True(restarted.Stop().Success);
        Assert.True(restarted.SelectMode("random").Success);
        Assert.False(CaorenCupCorePlugin.ResetModeSettings(restarted, "chaos", 1, true).Success);
        Assert.False(CaorenCupCorePlugin.ResetModeSettings(restarted, "random", 1, false).Success);
        Assert.False(CaorenCupCorePlugin.ResetModeSettings(restarted, "random", 2, true).Success);
        Assert.Equal("8", restarted.State.CvarOverrides!["css_random_income"]);
        Assert.True((await Done(CaorenCupCorePlugin.ResetModeSettings(restarted, "random", 1, true))).Success);
        Assert.Contains("恢复服主配置", _notices.Last());
        using var reset = Open();
        var snapshot = reset.ReadEntertainment();
        Assert.Equal("4", snapshot.Modes["random"]["css_random_income"]);
        Assert.Equal("all", snapshot.Modes["random"]["css_random_cards"]);
        Assert.Equal("4", snapshot.Modes["chaos"]["css_chaos_interval"]);
    }

    [Fact]
    public async Task Reset_reloads_actual_owner_configuration_and_does_not_modify_it()
    {
        const string owner = """{"games":["F05","F32"],"modifiers":[],"avoidRecent":false,"weights":[0,0,0,0,100],"space":false}""";
        File.WriteAllText(OwnerPath, owner);
        using var runtime = Open();
        Assert.True(runtime.SelectMode("chaos").Success);
        var original = runtime.ReadEntertainment().Modes["chaos"];
        Assert.Equal(5, original.Count);
        Assert.Equal("F05.F32", original["css_chaos_games"]);
        Assert.Equal("none", original["css_chaos_mods"]);
        Assert.Equal("0", original["css_chaos_recent"]);
        Assert.Equal("0.0.0.0.100", original["css_chaos_weights"]);
        Assert.True(ChaosPlugin.ParseOptions(["preset", "标准轮盘"], out var changes).Success);
        Assert.True((await Done(runtime.SetOverrides("chaos", changes, false))).Success);
        Assert.Equal("15.25.35.20.5", runtime.State.CvarOverrides!["css_chaos_weights"]);
        Assert.Equal("none", runtime.State.CvarOverrides["css_chaos_mods"]);
        Assert.True((await Done(runtime.SetPreparation(new Dictionary<string, string> { ["css_chaos_mods"] = "all" }, null))).Success);
        Assert.False(CaorenCupCorePlugin.ResetModeSettings(runtime, "chaos", 1, false).Success);
        Assert.True((await Done(CaorenCupCorePlugin.ResetModeSettings(runtime, "chaos", 1, true))).Success);
        Assert.Equal(original.OrderBy(x => x.Key), runtime.State.CvarOverrides.OrderBy(x => x.Key));
        Assert.Equal(owner, File.ReadAllText(OwnerPath));
        File.WriteAllText(OwnerPath, """{"games":["F01"]}""");
        Assert.True((await Done(runtime.ResetEntertainment("chaos"))).Success);
        Assert.Equal("F01", runtime.State.CvarOverrides["css_chaos_games"]);
    }

    [Fact]
    public async Task Invalid_or_unwritable_settings_never_change_state_or_announce_success()
    {
        using var runtime = Open();
        Assert.True(runtime.SelectMode("random").Success);
        var before = runtime.State;
        Assert.False(runtime.SetPreparation(new Dictionary<string, string>
            { ["css_random_income"] = "9", ["css_random_cards"] = "ant.not_real.quick_dash" }, null).Success);
        Directory.CreateDirectory(Path.Combine(_root, "first", "random.json"));
        Assert.False((await Done(runtime.SetOverride("css_random_income", "7", false))).Success);
        Assert.Same(before, runtime.State);
        Assert.Equal("4", runtime.ReadEntertainment().Modes["random"]["css_random_income"]);
        Assert.Empty(_notices);
        Assert.True(SpinWait.SpinUntil(() => Directory.GetFiles(Path.Combine(_root, "first"), "*.tmp").Length == 0, 2000));
    }

    [Fact]
    public void Bad_disk_document_is_not_replaced_or_replayed()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "first"));
        var path = Path.Combine(folder.FullName, "random.json");
        const string bad = """{"version":1,"mode":"random","overrides":{"css_random_income":"9","mp_freezetime":"20"}}""";
        File.WriteAllText(path, bad);
        using var runtime = Open();
        Assert.False(runtime.SelectMode("random").Success);
        Assert.False(runtime.Start().Success);
        Assert.DoesNotContain("random", runtime.ReadEntertainment().Modes.Keys);
        Assert.Equal(bad, File.ReadAllText(path));
    }

    [Theory]
    [InlineData("{")]
    [InlineData("""{"version":1,"mode":"random","overrides":{"css_random_cards":"ant.extra_jump.retired"}}""")]
    public async Task Broken_settings_require_explicit_authorized_recovery_and_keep_original(string bad)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "first"));
        var path = Path.Combine(folder.FullName, "random.json");
        File.WriteAllText(path, bad);
        using var runtime = Open();
        for (var i = 0; i < 80; i++) Assert.Contains("random", runtime.ReadEntertainment().RecoveryModes);
        Assert.Contains("/random reset", runtime.SelectMode("random").Message);
        Assert.Single(_logs);
        Assert.False(CaorenCupCorePlugin.ResetModeSettings(runtime, "random", 1, false).Success);
        Assert.True(runtime.SelectMode("chaos").Success);
        Assert.False(runtime.ResetEntertainment("random").Success);
        Assert.True(runtime.Stop().Success);
        Assert.Equal(bad, File.ReadAllText(path));
        var result = await Done(CaorenCupCorePlugin.ResetModeSettings(runtime, "random", 1, true));
        Assert.True(result.Success, result.Message);
        Assert.Equal(bad, File.ReadAllText(Assert.Single(Directory.GetFiles(folder.FullName, "*.bak"))));
        Assert.Empty(runtime.ReadEntertainment().RecoveryModes);
        Assert.Single(_notices);
        using var restarted = Open();
        Assert.True(restarted.SelectMode("random").Success);
        Assert.Equal("4", restarted.State.CvarOverrides!["css_random_income"]);
    }

    [Fact]
    public async Task Recovery_selection_replaces_healthy_preparation_without_changing_its_settings()
    {
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(_root, "first")).FullName, "chaos.json"), "{");
        using var runtime = Open();
        Assert.True(runtime.SelectMode("random").Success);
        Assert.True((await Done(runtime.SetOverride("css_random_income", "9", false))).Success);
        Assert.True(runtime.SelectForRecovery("chaos").Success);
        Assert.Equal("chaos", runtime.State.ModeId);
        Assert.Null(runtime.State.CvarOverrides);
        Assert.False(runtime.Start().Success);
        Assert.False(runtime.SetOverride("css_chaos_interval", "4", false).Success);
        Assert.True((await Done(runtime.ResetEntertainment("chaos"))).Success);
        Assert.Null(runtime.State.Error);
        Assert.Equal("1", runtime.State.CvarOverrides!["css_chaos_interval"]);
        Assert.True(runtime.SelectMode("random").Success);
        Assert.Equal("9", runtime.State.CvarOverrides!["css_random_income"]);
    }

    [Fact]
    public async Task A_recovery_cannot_overwrite_an_external_repair_while_waiting_for_commit()
    {
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(_root, "first")).FullName, "random.json");
        File.WriteAllText(path, "{");
        var scheduled = new TaskCompletionSource<Action>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var runtime = Open(dispatch: callback => scheduled.SetResult(callback));
        Assert.True(runtime.SelectForRecovery("random").Success);
        var reset = runtime.ResetEntertainment("random");
        var commit = await scheduled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        const string repaired = """{"version":1,"mode":"random","overrides":{"css_random_income":"13"}}""";
        File.WriteAllText(path, repaired);
        commit();
        Assert.False((await Done(reset)).Success);
        Assert.Equal(repaired, File.ReadAllText(path));
        Assert.Empty(runtime.ReadEntertainment().RecoveryModes);
        Assert.Equal("13", runtime.State.CvarOverrides!["css_random_income"]);
        Assert.Empty(_notices);
    }

    [Fact]
    public async Task Locked_recovery_file_is_left_untouched_until_an_explicit_retry()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "first")).FullName;
        var path = Path.Combine(folder, "random.json");
        File.WriteAllText(path, "{");
        using var runtime = Open();
        Assert.Contains("random", runtime.ReadEntertainment().RecoveryModes);
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var failed = await Done(runtime.ResetEntertainment("random"));
            Assert.False(failed.Success);
        }
        Assert.Equal("{", File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(folder, "*.bak"));
        Assert.Empty(_notices);
        Assert.True((await Done(runtime.ResetEntertainment("random"))).Success);
        Assert.Single(Directory.GetFiles(folder, "*.bak"));
    }

    [Fact]
    public async Task Owner_source_must_still_be_valid_when_recovering()
    {
        var path = Path.Combine(Directory.CreateDirectory(Path.Combine(_root, "first")).FullName, "chaos.json");
        File.WriteAllText(path, "{");
        using var runtime = Open();
        Assert.Contains("chaos", runtime.ReadEntertainment().RecoveryModes);
        File.WriteAllText(OwnerPath, """{"games":["F99"]}""");
        Assert.False((await Done(runtime.ResetEntertainment("chaos"))).Success);
        Assert.Equal("{", File.ReadAllText(path));
        File.WriteAllText(OwnerPath, """{"games":["F32"],"modifiers":[]}""");
        Assert.True((await Done(runtime.ResetEntertainment("chaos"))).Success);
        Assert.True(runtime.SelectMode("chaos").Success);
        Assert.Equal("F32", runtime.State.CvarOverrides!["css_chaos_games"]);
        Assert.Equal("none", runtime.State.CvarOverrides["css_chaos_mods"]);
    }

    [Fact]
    public async Task Pending_write_is_a_barrier_and_duplicate_overrides_skip_disk()
    {
        var dispatched = new TaskCompletionSource<Action>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var runtime = Open(dispatch: callback => dispatched.SetResult(callback));
        Assert.True(runtime.SelectMode("random").Success);
        var before = runtime.State;
        var result = runtime.SetOverride("css_random_income", "7", false);
        Assert.True(result.Pending);
        var commit = await dispatched.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(result.Completion!.IsCompleted);
        Assert.False(runtime.Start().Success);
        Assert.False(runtime.SelectMode("chaos").Success);
        Assert.False(runtime.Stop().Success);
        Assert.False(runtime.ResetEntertainment("random").Success);
        Assert.False(runtime.SetOverride("css_random_income", "5", false).Success);
        Assert.Same(before, runtime.State);
        Assert.Empty(_notices);
        commit();
        Assert.True((await result.Completion).Success);
        var path = Path.Combine(_root, "first", "random.json");
        var written = File.GetLastWriteTimeUtc(path);
        var same = runtime.SetPreparation(new Dictionary<string, string> { ["css_random_income"] = "7" }, null);
        Assert.True(same.Success);
        Assert.Null(same.Completion);
        Assert.Equal(written, File.GetLastWriteTimeUtc(path));
        Assert.Single(_notices);
        Assert.Equal("7", runtime.ReadEntertainment().Modes["random"]["css_random_income"]);
    }

    [Fact]
    public async Task Dispatch_failure_leaves_old_file_and_notice_failure_does_not_undo_commit()
    {
        var reject = false;
        using var runtime = Open(dispatch: callback =>
        {
            if (reject) throw new InvalidOperationException("dispatch failed");
            callback();
        });
        Assert.True(runtime.SelectMode("random").Success);
        Assert.True((await Done(runtime.SetOverride("css_random_income", "7", false))).Success);
        reject = true;
        var failed = await Done(runtime.SetOverride("css_random_income", "9", false)).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(failed.Success);
        Assert.Equal("7", runtime.State.CvarOverrides!["css_random_income"]);
        using (var reload = Open()) Assert.Equal("7", reload.ReadEntertainment().Modes["random"]["css_random_income"]);
        reject = false;
        _breakNotice = true;
        var saved = await Done(runtime.SetOverride("css_random_income", "11", false)).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(saved.Success);
        Assert.Equal("11", saved.Entertainment!.Modes["random"]["css_random_income"]);
        Assert.Equal("11", runtime.State.CvarOverrides["css_random_income"]);
        using var restarted = Open();
        Assert.Equal("11", restarted.ReadEntertainment().Modes["random"]["css_random_income"]);
        Assert.True(runtime.Start().Success);
    }

    [Fact]
    public async Task Unload_before_callback_cannot_commit_or_hang()
    {
        var dispatched = new TaskCompletionSource<Action>(TaskCreationOptions.RunContinuationsAsynchronously);
        var runtime = Open(dispatch: callback => dispatched.SetResult(callback));
        Assert.True(runtime.SelectMode("random").Success);
        var save = runtime.SetOverride("css_random_income", "10", false);
        var late = await dispatched.Task.WaitAsync(TimeSpan.FromSeconds(5));
        runtime.Dispose();
        late();
        Assert.False((await Done(save).WaitAsync(TimeSpan.FromSeconds(5))).Success);
        Assert.False(File.Exists(Path.Combine(_root, "first", "random.json")));
        Assert.Empty(_notices);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Timeout_covers_slow_flush_and_callback_and_late_work_cannot_release_the_next_save(bool slowDisk)
    {
        var queued = System.Threading.Channels.Channel.CreateUnbounded<Action>();
        using var releaseDisk = new ManualResetEventSlim();
        var blocked = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        int writes = 0;
        using var runtime = Open(dispatch: callback => queued.Writer.TryWrite(callback), flush: file =>
        {
            if (Interlocked.Increment(ref writes) == 1 && slowDisk)
            {
                blocked.SetResult(file.Name);
                releaseDisk.Wait(TimeSpan.FromSeconds(5));
            }
            file.Flush(true);
        }, deadlineMs: 800);
        Assert.True(runtime.SelectMode("random").Success);
        var first = runtime.SetOverride("css_random_income", "7", false);
        var late = slowDisk ? null : await queued.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        var temporary = slowDisk ? await blocked.Task.WaitAsync(TimeSpan.FromSeconds(3)) : null;
        var timeout = await Done(first).WaitAsync(TimeSpan.FromSeconds(3));
        Assert.False(timeout.Success);
        Assert.Contains("超时", timeout.Message);
        Assert.Equal("4", runtime.State.CvarOverrides!["css_random_income"]);
        var next = runtime.SetOverride("css_random_income", "8", false);
        var commit = await queued.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));
        releaseDisk.Set();
        late?.Invoke();
        if (temporary is not null)
            Assert.True(SpinWait.SpinUntil(() => !File.Exists(temporary), 500));
        Assert.False(runtime.Start().Success);
        Assert.False(runtime.SetOverride("css_random_income", "9", false).Pending);
        Assert.Empty(_notices);
        commit();
        Assert.True((await Done(next)).Success);
        Assert.Single(_notices);
        using var restarted = Open();
        Assert.Equal("8", restarted.ReadEntertainment().Modes["random"]["css_random_income"]);
    }

    public void Dispose()
    {
        CaorenCupGameModeRegistry.Unregister(_random);
        CaorenCupGameModeRegistry.Unregister(_chaos);
        Directory.Delete(_root, recursive: true);
    }
}
