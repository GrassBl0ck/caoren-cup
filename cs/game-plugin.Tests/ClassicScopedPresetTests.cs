using CaorenCup.Features;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class ClassicScopedPresetTests
{
    [Fact]
    public void Catalog_uses_only_the_retained_scoped_ids_and_keeps_names_as_aliases()
    {
        int[] expected = [2,3,4,6,8,9,11,13,14,15,16,17,18,19,20,21,22,23,25,26,28];
        Assert.Equal(expected, ClassicPresetRules.Catalog.Select(r => r.Id));
        foreach (var r in ClassicPresetRules.Catalog)
        {
            Assert.Same(r, ClassicPresetRules.Find(r.Key.ToUpperInvariant()));
            Assert.Same(r, ClassicPresetRules.Find(r.Id.ToString()));
        }
        foreach (string bad in new[] { "29", "nosound", "0", "36", "duel_awp", "typo" })
            Assert.Null(ClassicPresetRules.Find(bad));
    }

    [Theory]
    [InlineData("t", 2, true)] [InlineData("t", 3, false)]
    [InlineData("CT", 3, true)] [InlineData("ct", 2, false)]
    [InlineData("all", 1, false)] [InlineData("all", 2, true)] [InlineData("all", 3, true)]
    public void Team_selectors_are_live_not_a_snapshot(string input, byte team, bool applies)
    {
        Assert.True(ClassicTarget.TryGroup(input, out var scope));
        Assert.Equal(applies, scope.Matches(team, 123));
    }

    [Theory]
    [InlineData("vip")] [InlineData("t2")] [InlineData("0")] [InlineData("")] [InlineData("both")]
    public void Unknown_tokens_are_not_all(string input) => Assert.False(ClassicTarget.TryGroup(input, out _));

    [Fact]
    public void Newer_selection_wins_only_for_matching_players_and_reset_reveals_earlier_rule()
    {
        var rules = new ClassicPresetRules();
        var high = ClassicPresetRules.Find("22")!;
        var low = ClassicPresetRules.Find("23")!;
        rules.Set(high, new ClassicTarget(0), 8);
        rules.Set(low, new ClassicTarget(3), 9);
        Assert.Equal(high, rules.For(2, 121)!.Rule);
        Assert.Equal(low, rules.For(3, 122)!.Rule);
        Assert.Null(rules.For(1, 122));
        rules.Set(high, new ClassicTarget(0, 122), 10);
        Assert.Equal(high, rules.For(3, 122)!.Rule);
        Assert.Equal(low, rules.For(3, 123)!.Rule);
        rules.Disconnect(122);
        Assert.Equal(low, rules.For(3, 122)!.Rule);
        rules.Remove(low);
        Assert.Equal(high, rules.For(3, 123)!.Rule);
        rules.Clear();
        Assert.False(rules.Active);
    }

    [Theory]
    [InlineData(2, 1, 1)] [InlineData(2, 2, 0)] [InlineData(2, 6, 0)]
    [InlineData(3, 1, 0)] [InlineData(3, 2, 0)] [InlineData(3, 3, 0)]
    [InlineData(3, 4, 0)] [InlineData(3, 5, 0)] [InlineData(3, 6, 1)] [InlineData(3, 7, 1)]
    public void Incoming_bullet_uses_the_shooters_own_hit_rule(int id, int hit, float expected)
    {
        Assert.Equal(expected, ClassicPresetRules.DamageFactor(id, 0, true, hit, false, false, false));
        Assert.Equal(1, ClassicPresetRules.DamageFactor(0, id, true, hit, false, false, false));
    }

    [Theory]
    [InlineData(9, 0, true, false, .25f)] [InlineData(9, 0, false, true, .75f)]
    [InlineData(11, 0, true, false, .13f)] [InlineData(14, 0, true, false, .35f)]
    [InlineData(0, 15, true, false, .15f)] [InlineData(0, 15, false, true, .25f)]
    [InlineData(9, 15, true, false, .0375f)] [InlineData(0, 9, true, false, 1f)]
    public void Projectile_and_recipient_rules_do_not_leak(int a, int v, bool he, bool fire, float expected)
        => Assert.Equal(expected, ClassicPresetRules.DamageFactor(a,v,false,0,he,fire,false), 5);

    [Theory]
    [InlineData(16,.05f)] [InlineData(18,.625f)] [InlineData(20,0f)] [InlineData(21,0f)]
    [InlineData(23,0f)] [InlineData(28,0f)] [InlineData(22,1f)]
    public void Fall_protection_uses_the_falling_player(int id, float expected)
        => Assert.Equal(expected, ClassicPresetRules.DamageFactor(0,id,false,0,false,false,true));

    [Theory]
    [InlineData(-1,6,6)] [InlineData(0,7,7)] [InlineData(1,6,1)] [InlineData(-1,0,0)]
    public void Missing_trace_falls_back_to_the_engine_hit_group(int traced,int recorded,int expected)
        => Assert.Equal(expected,ClassicPresetRules.HitGroup(traced,recorded));

    [Fact]
    public void Leg_only_does_not_turn_unlocated_explosions_into_leg_hits()
        => Assert.Equal(0,ClassicPresetRules.DamageFactor(3,0,false,0,true,false,false));

    [Fact]
    public void Wave_preserves_steps_reverses_and_dwells_without_an_abrupt_jump()
    {
        var phases = Enumerable.Range(0, 37).Select(i => ClassicPresetRules.WaveGravity(600*i)).ToArray();
        Assert.Equal(800, phases[0]); Assert.Equal(800, phases[36]); Assert.Equal(-800, phases.Min());
        Assert.Equal(17, phases.Distinct().Count());
        Assert.All(phases.Zip(phases.Skip(1)), pair => Assert.InRange(Math.Abs(pair.First-pair.Second), 0, 100));
        Assert.True(phases.Count(x=>x == -800) > 1 && phases.Count(x=>x == 800) > 2);
        for (int i = 0; i < 36; i++) Assert.Equal(phases[i], ClassicPresetRules.WaveGravity(i*600+599));
    }

    [Theory]
    [InlineData("heal", 0)] [InlineData("reg",45)] [InlineData("imm",2.59f)] [InlineData("res",20)]
    public void Four_syringes_have_independent_effect_durations(string word,float duration)
    {
        Assert.True(ClassicHealthShots.TryKind(word, out var kind));
        Assert.Equal(duration, ClassicHealthShots.Duration(kind));
        Assert.False(ClassicHealthShots.TryKind("invalid", out _));
    }
    [Theory]
    [InlineData(0,0)] [InlineData(1,3)] [InlineData(22.5f,67)] [InlineData(45,135)] [InlineData(60,135)]
    public void Regen_catches_up_without_overhealing(float seconds, int amount) => Assert.Equal(amount, ClassicHealthShots.RegenTotal(seconds));
}

