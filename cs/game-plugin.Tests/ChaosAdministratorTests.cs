using CaorenCup.Gamemodes.Chaos;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class ChaosAdministratorTests
{
    private static readonly DrawConditions Ready = new(true, true, true, true, true, true, true, true, true);

    [Theory]
    [InlineData("原汁原味", "100.0.0.0.0", true)]
    [InlineData("标准轮盘", "15.25.35.20.5", false)]
    [InlineData("疯狂轮盘", "0.10.30.40.20", true)]
    [InlineData("彻底疯狂", "0.0.0.0.100", true)]
    public void Presets_reach_the_real_draft(string name, string expected, bool custom)
    {
        Assert.True(ChaosPlugin.ParseOptions(["preset", name], out var values).Success);
        Assert.Equal(expected, values["css_chaos_weights"]);
        var options = ChaosOptions.Parse(new(), values);
        Assert.Equal(custom, options.Custom);
        Assert.Contains(name, options.Summary());
        var draft = new ChaosDraft(options.Settings, new Random(71));
        var weights = ChaosRules.Current.Presets[name];
        for (int i = 0; i < 15; i++)
        {
            var pick = Assert.IsType<ChaosSelection>(draft.Next(Ready));
            Assert.True(weights[pick.Requested] > 0);
            Assert.InRange(pick.Actual, 0, pick.Requested);
            draft.Commit(pick, options.Interval, Ready);
            if (draft.SwapNext) draft.Commit(draft.Next(Ready)!, options.Interval, Ready);
        }
    }

    [Theory]
    [InlineData("interval", "+1")]
    [InlineData("interval", " 5")]
    [InlineData("recent", "2")]
    [InlineData("recent", "true ")]
    [InlineData("weights", "15.25.35.20.4")]
    [InlineData("weights", "0.0.0.100")]
    [InlineData("weights", "0.0..0.100")]
    [InlineData("weights", "0.0.0.101.-1")]
    [InlineData("games", "")]
    [InlineData("games", "none")]
    [InlineData("games", "F32.F32")]
    [InlineData("games", "F32.H01")]
    [InlineData("games", "F43")]
    [InlineData("games", "F32;quit")]
    [InlineData("mods", "H01.H01")]
    [InlineData("mods", "all.H01")]
    [InlineData("mods", "F32")]
    [InlineData("mods", "H01.H05\n")]
    [InlineData("mods", "H01.H05.")]
    [InlineData("mods", "H01 H05")]
    [InlineData("budget", "10")]
    [InlineData("exclusive", "1")]
    public void Invalid_or_removed_settings_are_refused_before_launch(string key, string value)
    {
        Assert.Throws<InvalidDataException>(() => ChaosOptions.Parse(new(),
            new Dictionary<string, string> { ["css_chaos_" + key] = value }));
        Assert.False(ChaosPlugin.ParseOptions([key, value], out _).Success);
    }

    [Fact]
    public void Explicit_pools_replace_local_defaults_but_omitted_values_are_inherited()
    {
        var local = new ChaosSettings { Games = ["F32"], Modifiers = ["H01", "H05"], Space = false };
        var options = ChaosOptions.Parse(local, new Dictionary<string, string>
        {
            ["css_chaos_interval"] = "5", ["css_chaos_recent"] = "0", ["css_chaos_weights"] = "0.0.0.0.100"
        });
        Assert.True(options.Custom);
        Assert.False(options.Settings.AvoidRecent);
        Assert.False(options.Settings.Space);
        var draft = new ChaosDraft(options.Settings, new Random(32));
        var first = Assert.IsType<ChaosSelection>(draft.Next(Ready));
        Assert.Equal("F32", first.Game.Id);
        Assert.Equal(new[] { "H01", "H05" }, first.Items.Order().ToArray());
        draft.Commit(first, options.Interval, Ready);
        Assert.Equal(4, draft.RoundsLeft);
        Assert.Same(first, draft.Next(Ready));
        var reset = ChaosOptions.Parse(local, new Dictionary<string, string>
        {
            ["css_chaos_games"] = "all", ["css_chaos_mods"] = "all"
        });
        Assert.False(reset.Custom);
        var limited = ChaosOptions.Parse(local, new Dictionary<string, string>
        {
            ["css_chaos_games"] = "F39", ["css_chaos_mods"] = "none"
        });
        var isolated = new ChaosDraft(limited.Settings, new Random(39));
        Assert.Null(isolated.Next(Ready with { Effects = false }));
        var pick = Assert.IsType<ChaosSelection>(isolated.Next(Ready));
        Assert.Equal("F39", pick.Game.Id);
        Assert.Empty(pick.Items);
        Assert.Throws<InvalidDataException>(() => ChaosOptions.Parse(local,
            new Dictionary<string, string> { ["css_chaos_interval"] = new string('0', 2048) + "1" }));
    }

    [Fact]
    public void Menu_rejects_non_admin_offline_and_stale_snapshots()
    {
        Assert.NotNull(ChaosAdministration.Refusal(false, true, 17, 17));
        Assert.NotNull(ChaosAdministration.Refusal(true, false, 17, 17));
        Assert.NotNull(ChaosAdministration.Refusal(true, true, 16, 17));
        Assert.Null(ChaosAdministration.Refusal(true, true, 17, 17));
    }

    private sealed class FirstDraw : Random
    {
        public override int Next(int maxValue) => 0;
    }

    [Theory]
    [InlineData("true", "F39")]
    [InlineData("false", "F32")]
    public void Recent_switch_controls_the_game_deck(string recent, string expected)
    {
        var options = ChaosOptions.Parse(new(), new Dictionary<string, string>
        {
            ["css_chaos_games"] = "F32.F39", ["css_chaos_mods"] = "none", ["css_chaos_recent"] = recent
        });
        var draft = new ChaosDraft(options.Settings, new FirstDraw());
        var current = draft.Next(Ready)!;
        Assert.Equal("F32", current.Game.Id);
        draft.Commit(current, options.Interval, Ready);
        Assert.Equal(expected, draft.Next(Ready)!.Game.Id);
    }

    [Fact]
    public void Redraw_is_deferred_cancellable_and_can_interrupt_a_multi_round_group()
    {
        var draft = new ChaosDraft(new() { Games = ["F32", "F39"] }, new Random(32));
        var current = draft.Exact("F32", ["H01"], Ready)!;
        draft.Commit(current, 5, Ready);
        Assert.True(ChaosAdministration.Change(draft, 1, 0, Ready, "repeat", []).Success);
        Assert.Equal(current.Items, draft.Pending!.Items);
        Assert.True(ChaosAdministration.Change(draft, 1, 0, Ready, "reroll", []).Success);
        Assert.Null(draft.Pending);
        Assert.False(ChaosAdministration.Change(draft, 1, 0, Ready, "reroll", []).Success);
        Assert.Contains("重新随机", ChaosAdministration.Plan(draft, 1, []));
        Assert.Same(current, draft.Current);
        Assert.True(ChaosAdministration.Change(draft, 1, 0, Ready, "cancel", []).Success);
        Assert.False(ChaosAdministration.Change(draft, 1, 0, Ready, "cancel", []).Success);
        Assert.Same(current, draft.Next(Ready));
        Assert.True(ChaosAdministration.Change(draft, 1, 0, Ready, "reroll", []).Success);
        var next = draft.Next(Ready)!;
        Assert.Equal("F39", next.Game.Id);
        draft.Commit(next, 5, Ready);
        Assert.False(draft.Redraw);
        Assert.Same(next, draft.Next(Ready));
    }

    [Fact]
    public void Pair_and_opening_are_protected_even_when_the_first_game_is_disabled()
    {
        var draft = new ChaosDraft(new() { Games = ["F05", "F32"] }, new Random(32));
        var current = draft.Exact("F05", [], Ready)!;
        draft.Commit(current, 5, Ready);
        Assert.False(ChaosAdministration.Change(draft, 1, 3, Ready, "F32", []).Success);
        Assert.True(ChaosAdministration.Change(draft, 1, 2, Ready, "ban", ["F05"]).Success);
        Assert.False(ChaosAdministration.Change(draft, 1, 2, Ready, "ban", ["F32"]).Success);
        Assert.True(ChaosAdministration.Change(draft, 1, 2, Ready, "F32", ["H01"]).Success);
        Assert.Contains("第 2 回合交换身份", ChaosAdministration.Plan(draft, 1, []));
        Assert.Contains("第 3 回合指定", ChaosAdministration.Plan(draft, 1, []));
        Assert.Same(current, draft.Next(Ready));
        draft.Commit(current, 5, Ready);
        Assert.Equal("F32", draft.Next(Ready)!.Game.Id);
        Assert.False(draft.Allowed("F05"));
        draft.Reset();
        Assert.True(draft.Allowed("F05"));
        Assert.Null(draft.Pending);
    }

    [Fact]
    public void Modifier_edits_use_real_whitelists_and_kept_queue_survives_rejected_operations()
    {
        var draft = new ChaosDraft(new() { Games = ["F32"], Modifiers = ["H01", "H05", "W07"] }, new Random(32));
        Assert.True(ChaosAdministration.Change(draft, 1, 0, Ready, "mods", ["H01"]).Success);
        Assert.Equal("F32", draft.Pending!.Game.Id);
        Assert.True(ChaosAdministration.Change(draft, 1, 0, Ready, "mods", ["H01", "H05"]).Success);
        var pending = draft.Pending;
        Assert.False(ChaosAdministration.Change(draft, 1, 0, Ready, "mods", ["H05", "H01"]).Success);
        Assert.False(ChaosAdministration.Change(draft, 1, 0, Ready, "F32", ["W07"]).Success);
        Assert.False(ChaosAdministration.Change(draft, 1, 0, Ready, "ban", ["H01"]).Success);
        Assert.False(ChaosAdministration.Change(draft, 1, 0, Ready, "F39", []).Success);
        Assert.Same(pending, draft.Pending);
        Assert.Null(draft.Next(Ready with { Restrict = false }));
        Assert.True(ChaosAdministration.Change(draft, 1, 0, Ready, "mods", []).Success);
        Assert.True(ChaosAdministration.Change(draft, 1, 0, Ready, "ban", ["H01"]).Success);
        Assert.False(ChaosAdministration.Change(draft, 1, 0, Ready, "ban", ["H01"]).Success);
        Assert.False(ChaosAdministration.Change(draft, 1, 0, Ready, "F32", ["H01"]).Success);
        var rolled = draft.Roll(ChaosRules.Current.Games.Single(g => g.Id == "F32"), Ready, 4);
        Assert.DoesNotContain("H01", rolled.Items);
        Assert.DoesNotContain("W07", rolled.Items);
        draft.Reset();
        Assert.True(draft.Allowed("H01"));
    }
}
