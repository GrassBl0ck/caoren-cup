using CaotaiCup.Contracts.MatchRuntime;
using CaotaiCupPlugin.MatchRuntime;
using CaotaiCupPlugin.Practice;
using Xunit;

namespace CaotaiCupPlugin.Tests;

public sealed class PracticeRuntimeTests
{
    [Fact]
    public void Practice_is_mutually_exclusive_with_formal_match_runtime()
    {
        var runtime = CreateRuntime(out _);

        var blocked = runtime.Start("de_mirage", formalMatchActive: true);
        var started = runtime.Start("de_mirage", formalMatchActive: false);
        var duplicate = runtime.Start("de_mirage", formalMatchActive: false);

        Assert.Equal("FORMAL_MATCH_ACTIVE", blocked.Code);
        Assert.True(started.Ok);
        Assert.Equal(PracticeStage.Active, runtime.Stage);
        Assert.Equal("ALREADY_ACTIVE", duplicate.Code);
    }

    [Fact]
    public void Practice_captures_cvars_once_and_restores_them_on_stop()
    {
        var current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["sv_cheats"] = "0",
            ["sv_infinite_ammo"] = "0",
            ["mp_roundtime"] = "1.92",
        };
        var commands = new List<string>();
        var runtime = new PracticeRuntime(
            (name, fallback) => current.GetValueOrDefault(name, fallback),
            command => commands.Add(command));

        runtime.Start("de_mirage", formalMatchActive: false);
        var stopped = runtime.Stop();

        Assert.True(stopped.Ok);
        Assert.Contains("sv_cheats 1", commands);
        Assert.Contains("sv_infinite_ammo 1", commands);
        Assert.Contains("mp_roundtime 60", commands);
        Assert.Contains("mp_warmup_end", commands);
        Assert.Contains("mp_restartgame 1", commands);
        Assert.Contains("sv_cheats 0", commands);
        Assert.Contains("sv_infinite_ammo 0", commands);
        Assert.Contains("mp_roundtime 1.92", commands);
        Assert.Equal(PracticeStage.Inactive, runtime.Stage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Server_owned_cheats_are_not_snapshotted_on_stop_or_failed_start(bool failStart)
    {
        var commands = new List<string>();
        var reads = new List<string>();
        var runtime = new PracticeRuntime((key, fallback) =>
        {
            reads.Add(key);
            return key == "sv_cheats" ? "0" : fallback;
        }, command =>
        {
            commands.Add(command);
            if (failStart && command == "mp_warmup_end") throw new InvalidOperationException();
        }) { KeepCheatsEnabled = true };
        Assert.Equal(!failStart, runtime.Start("de_dust2", false).Ok);
        Assert.True(runtime.Stop().Ok);
        Assert.DoesNotContain("sv_cheats", reads);
        Assert.Equal("sv_cheats 1", Assert.Single(commands, c => c.StartsWith("sv_cheats ", StringComparison.OrdinalIgnoreCase)));
        Assert.Contains("sv_infinite_ammo 0", commands);
    }

    [Fact]
    public void Practice_actions_emit_only_fixed_server_commands()
    {
        var runtime = CreateRuntime(out var commands);
        runtime.Start("de_mirage", formalMatchActive: false);

        Assert.True(runtime.RethrowLastGrenade().Ok);
        Assert.True(runtime.ClearGrenades().Ok);
        Assert.True(runtime.AddBot(crouched: true).Ok);
        Assert.True(runtime.RemoveBots().Ok);
        Assert.True(runtime.TeleportToSpawn(PracticeSpawnSide.CounterTerrorist).Ok);
        Assert.True(runtime.SetGodMode(enabled: true).Ok);
        Assert.True(runtime.SetImpacts(enabled: true).Ok);
        Assert.True(runtime.SetTrajectory(enabled: false).Ok);

        Assert.Contains("sv_rethrow_last_grenade", commands);
        Assert.Contains("ent_fire smokegrenade_projectile kill", commands);
        Assert.Contains("bot_add", commands);
        Assert.Contains("bot_crouch 1", commands);
        Assert.Contains("bot_kick", commands);
        Assert.Contains("setpos_player @me ct", commands);
        Assert.Contains("god 1", commands);
        Assert.Contains("sv_showimpacts 1", commands);
        Assert.Contains("sv_grenade_trajectory_prac_pipreview 0", commands);
        Assert.DoesNotContain(commands, command => command.Contains(';') || command.Contains('\n'));
    }

    [Fact]
    public void Practice_actions_are_rejected_when_runtime_is_inactive()
    {
        var runtime = CreateRuntime(out _);

        Assert.Equal("PRACTICE_INACTIVE", runtime.RethrowLastGrenade().Code);
        Assert.Equal("PRACTICE_INACTIVE", runtime.AddBot(crouched: false).Code);
    }

    [Fact]
    public async Task Lineups_are_utf8_and_isolated_by_steam_and_map()
    {
        using var temp = new TemporaryDirectory();
        var store = new PracticeLineupStore(temp.Path);
        var lineup = new PracticeLineup("smoke-a", "A点烟", "封警家", "smokegrenade", 1, 2, 3, 4, 5);

        await store.SaveAsync("76561198000000001", "de_mirage", lineup);

        Assert.Equal(lineup, Assert.Single(await store.ListAsync("76561198000000001", "de_mirage")));
        Assert.Empty(await store.ListAsync("76561198000000002", "de_mirage"));
        Assert.Empty(await store.ListAsync("76561198000000001", "de_inferno"));
        Assert.Contains("A点烟", File.ReadAllText(Assert.Single(Directory.GetFiles(temp.Path, "*.json", SearchOption.AllDirectories))));
    }

    [Fact]
    public async Task Corrupt_lineup_primary_falls_back_to_previous_copy()
    {
        using var temp = new TemporaryDirectory();
        var store = new PracticeLineupStore(temp.Path);
        var first = new PracticeLineup("first", "第一版", null, "flashbang", 1, 2, 3, 4, 5);
        var second = first with { Name = "第二版" };
        await store.SaveAsync("76561198000000001", "de_mirage", first);
        await store.SaveAsync("76561198000000001", "de_mirage", second);
        var primary = Assert.Single(
            Directory.GetFiles(temp.Path, "*.json", SearchOption.AllDirectories),
            path => !path.EndsWith(".previous.json", StringComparison.Ordinal));
        File.WriteAllText(primary, "{broken");

        var restored = await store.ListAsync("76561198000000001", "de_mirage");

        Assert.Equal("第一版", Assert.Single(restored).Name);
    }

    [Theory]
    [InlineData("../outside", "de_mirage")]
    [InlineData("76561198000000001", "../de_mirage")]
    [InlineData("bad", "de_mirage")]
    public async Task Lineup_paths_reject_untrusted_steam_or_map_values(string steamId, string mapName)
    {
        using var temp = new TemporaryDirectory();
        var store = new PracticeLineupStore(temp.Path);

        await Assert.ThrowsAsync<ArgumentException>(() => store.ListAsync(steamId, mapName));
    }

    [Theory]
    [InlineData(".prac", PracticeCommandKind.Start)]
    [InlineData(".exitprac", PracticeCommandKind.Stop)]
    [InlineData(".rethrow", PracticeCommandKind.Rethrow)]
    [InlineData(".last", PracticeCommandKind.Last)]
    [InlineData(".clear", PracticeCommandKind.Clear)]
    [InlineData(".bot", PracticeCommandKind.AddBot)]
    [InlineData(".cbot", PracticeCommandKind.AddCrouchedBot)]
    [InlineData(".nobots", PracticeCommandKind.RemoveBots)]
    [InlineData(".ctspawn", PracticeCommandKind.CounterTerroristSpawn)]
    [InlineData(".tspawn", PracticeCommandKind.TerroristSpawn)]
    [InlineData(".god", PracticeCommandKind.God)]
    [InlineData(".impacts", PracticeCommandKind.Impacts)]
    [InlineData(".traj", PracticeCommandKind.Trajectory)]
    public void Practice_parser_keeps_legacy_commands(string text, PracticeCommandKind expected)
    {
        var parsed = PracticeCommandParser.Parse(text);

        Assert.True(parsed.Ok);
        Assert.Equal(expected, parsed.Command?.Kind);
    }

    [Fact]
    public void Practice_parser_supports_lineup_crud_without_free_form_server_commands()
    {
        Assert.Equal(PracticeCommandKind.SaveLineup, PracticeCommandParser.Parse(".savenade A点烟").Command?.Kind);
        Assert.Equal(PracticeCommandKind.LoadLineup, PracticeCommandParser.Parse(".loadnade smoke-a").Command?.Kind);
        Assert.Equal(PracticeCommandKind.DeleteLineup, PracticeCommandParser.Parse(".deletenade smoke-a").Command?.Kind);
        Assert.Equal("UNSAFE_COMMAND", PracticeCommandParser.Parse(".loadnade x;quit").Code);
        Assert.Equal("UNKNOWN_COMMAND", PracticeCommandParser.Parse(".rcon quit").Code);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Practice_clears_temporary_bot_and_god_settings_on_each_exit(bool hosted)
    {
        var runtime = CreateRuntime(out var commands);
        for (var round = 0; round < 2; round++)
        {
            commands.Clear();
            Assert.True(runtime.Start("de_mirage", false, () => hosted).Ok);
            Assert.True(runtime.AddBot(true).Ok);
            Assert.True(runtime.SetGodMode(true).Ok);
            Assert.True(runtime.Stop().Ok);
            Assert.Equal("ALREADY_INACTIVE", runtime.Stop().Code);
            Assert.Single(commands, command => command == "bot_crouch 0");
            Assert.Single(commands, command => command == "god 0");
        }
    }

    [Fact]
    public async Task Rapid_lineup_saves_and_deletes_preserve_each_acknowledged_change()
    {
        using var temp = new TemporaryDirectory();
        var store = new PracticeLineupStore(temp.Path);
        const string player = "76561198000000001";
        const string map = "de_mirage";
        var saves = Enumerable.Range(1, 8).Select(index => store.SaveAsync(player, map,
            new PracticeLineup($"spot-{index}", "A 点烟", null, "smokegrenade", index, 2, 3, 4, 5)));
        await Task.WhenAll(saves);
        Assert.Equal(8, (await store.ListAsync(player, map)).Count);
        var deletes = Enumerable.Range(1, 8).Select(index => store.DeleteAsync(player, map, $"spot-{index}"));
        Assert.All(await Task.WhenAll(deletes), Assert.True);
        Assert.Empty(await store.ListAsync(player, map));
    }

    [Fact]
    public void Delayed_lineups_require_the_same_session_map_and_connection()
    {
        var runtime = CreateRuntime(out _);
        Assert.True(runtime.Start("de_mirage", false).Ok);
        var target = new PracticeLineupTarget(runtime.Session!, "de_mirage", 76561198000000001, 5, 10);
        Assert.Equal("ALREADY_ACTIVE", runtime.Start("de_mirage", false).Code);
        bool CanDeliver() => target.IsCurrent(runtime, "de_mirage", target.SteamId, 5, 10);
        Assert.True(CanDeliver());
        Assert.False(target.IsCurrent(runtime, "de_mirage", 76561198000000002, 5, 10));
        Assert.False(target.IsCurrent(runtime, "de_mirage", target.SteamId, 6, 10));
        Assert.False(target.IsCurrent(runtime, "de_mirage", target.SteamId, 5, 11));
        Assert.False(target.IsCurrent(runtime, "de_dust2", target.SteamId, 5, 10));
        Assert.True(runtime.SetImpacts(false).Ok);
        Assert.True(runtime.SetTrajectory(false).Ok);
        Assert.True(runtime.Stop().Ok);
        Assert.False(CanDeliver());
        Assert.True(runtime.Start("de_mirage", false).Ok);
        Assert.False(CanDeliver());
        Assert.True(runtime.ImpactsEnabled);
        Assert.True(runtime.TrajectoryEnabled);
    }

    [Fact]
    public void Switching_bot_posture_and_removing_bots_restores_the_original_setting()
    {
        var commands = new List<string>();
        var runtime = new PracticeRuntime((name, fallback) => name == "bot_crouch" ? "1" : fallback, commands.Add);
        Assert.True(runtime.Start("de_mirage", false).Ok);
        commands.Clear();
        Assert.True(runtime.AddBot(true).Ok);
        Assert.True(runtime.AddBot(false).Ok);
        Assert.True(runtime.RemoveBots().Ok);
        Assert.True(runtime.Stop().Ok);
        Assert.Equal(["bot_crouch 1", "bot_crouch 0", "bot_crouch 1"],
            commands.Where(command => command.StartsWith("bot_crouch ")));
    }

    private static PracticeRuntime CreateRuntime(out List<string> commands)
    {
        commands = [];
        var output = commands;
        return new PracticeRuntime((_, fallback) => fallback, command => output.Add(command));
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "caoren-practice-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
