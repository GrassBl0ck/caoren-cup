using CaorenCup.Features;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class PresetReplacementTests
{
    [Fact]
    public void Lookup_rejects_empty_tokens_unused_ids_and_near_match_names()
    {
        string[] invalid = ["", " ", "1", "5", "7", "10", "12", "24", "27", "gravity-wave", "headshott"];
        foreach (string token in invalid)
            Assert.Null(ClassicPresetRules.Find(token));
    }

    [Fact]
    public void Reselecting_the_same_preset_refreshes_the_players_selection_tick()
    {
        var rules = new ClassicPresetRules();
        var wave = ClassicPresetRules.Find("gravity_wave")!;
        var player = new ClassicTarget(0, 101);
        rules.Set(wave, player, 100);
        Assert.Equal(100, rules.For(2, 101)!.Tick);

        rules.Set(wave, player, 700);
        var selection = Assert.IsType<ClassicSelection>(rules.For(2, 101));
        Assert.Same(wave, selection.Rule);
        Assert.Equal(700, selection.Tick);
    }

    [Fact]
    public void Replacing_a_personal_preset_discards_it_and_reset_reveals_the_team_rule()
    {
        var rules = new ClassicPresetRules();
        var fallback = ClassicPresetRules.Find("highgravity")!;
        var original = ClassicPresetRules.Find("headshot")!;
        var replacement = ClassicPresetRules.Find("nohead")!;
        var player = new ClassicTarget(0, 101);
        rules.Set(fallback, new ClassicTarget(2), 1);
        rules.Set(original, player, 2);
        Assert.Same(original, rules.For(2, 101)!.Rule);

        rules.Set(replacement, player, 3);
        Assert.Same(replacement, rules.For(2, 101)!.Rule);
        Assert.False(rules.Remove(original));
        Assert.True(rules.Remove(replacement));
        Assert.Same(fallback, rules.For(2, 101)!.Rule);
    }

    [Fact]
    public void Replacing_one_players_preset_preserves_a_teammates_identical_choice()
    {
        var rules = new ClassicPresetRules();
        var original = ClassicPresetRules.Find("fly")!;
        var replacement = ClassicPresetRules.Find("flyshoot")!;
        var player = new ClassicTarget(0, 101);
        rules.Set(original, player, 1);
        rules.Set(original, new ClassicTarget(0, 102), 2);

        rules.Set(replacement, player, 3);
        Assert.Same(replacement, rules.For(2, 101)!.Rule);
        var teammate = Assert.IsType<ClassicSelection>(rules.For(2, 102));
        Assert.Same(original, teammate.Rule);
        Assert.Equal(2, teammate.Tick);
    }
}
