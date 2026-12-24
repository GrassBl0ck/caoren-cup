using CaorenCup.Gamemodes.Random;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class RandomBattleEvidenceTests
{
    [Theory]
    [InlineData(140, 100, .4f, 140, 100, 40)]
    [InlineData(70, 100, .4f, 140, 50, 20)]
    [InlineData(0, 100, .4f, 140, 0, 0)]
    [InlineData(55, 100, 0f, 70, 55, 0)]
    public void Generated_and_amplified_damage_never_duplicate_the_same_loss(
        int actual, int baseline, float bonus, int submitted, int direct, int extra)
    {
        var credit = BattleRules.Split(actual, baseline, bonus, submitted);
        Assert.Equal(direct, credit.Direct);
        Assert.Equal(extra, credit.Extra);
        Assert.Equal(actual, credit.Direct + credit.Extra);
    }

    [Fact]
    public void Honor_damage_is_capped_per_attacker_per_special_life_not_in_the_scoreboard()
    {
        Assert.Equal(500, BattleRules.Credited(1500, 0, true));
        Assert.Equal(50, BattleRules.Credited(1500, 450, true));
        Assert.Equal(0, BattleRules.Credited(20, 500, true));
        Assert.Equal(1500, BattleRules.Credited(1500, 500, false));
    }

    [Fact]
    public void Four_sources_require_four_unique_victims_even_with_revivals()
    {
        HashSet<string>[] sources = [["a", "b"], ["a"], ["b", "c"], ["a", "c"]];
        Assert.False(BattleRules.FourDistinct(sources));
        sources[3].Add("d");
        Assert.True(BattleRules.FourDistinct(sources));
        sources[1].Clear();
        Assert.False(BattleRules.FourDistinct(sources));
    }

    [Fact]
    public void A_protected_player_or_small_maximum_is_not_a_critical_kill()
    {
        Assert.True(BattleRules.Critical(10, 100, 0, false));
        Assert.False(BattleRules.Critical(10, 99, 0, false));
        Assert.False(BattleRules.Critical(11, 500, 0, false));
        Assert.False(BattleRules.Critical(1, 100, 1, false));
        Assert.False(BattleRules.Critical(1, 100, 0, true));
        Assert.False(BattleRules.Critical(0, 100, 0, false));
    }

    [Fact]
    public void Contribution_keeps_associations_separate_and_does_not_promote_an_idle_card()
    {
        var card = new CardEvidence();
        card.Add("rounds", 12, false);
        Assert.Equal(0, card.Summary().Weight);
        card.Add("cardDamage", 50, false);
        card.Add("cardDamage", 80, false);
        card.Add("assistedKills", 1, false);
        card.Add("topDamage", 80, true);
        card.Add("topDamage", 50, true);
        Assert.Equal(130, card.Total("cardDamage"));
        Assert.Equal(80, card.Total("topDamage"));
        var summary = card.Summary();
        Assert.Contains("直接伤害 130", summary.Text);
        Assert.Contains("关联击杀 1", summary.Text);
        Assert.True(summary.Weight > 0);
    }
}
