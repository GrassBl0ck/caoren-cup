using CaorenCup.Gamemodes.Random;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class RandomThirdTests
{
    private static BuffDefinition Card(string key) => RandomCatalog.Find(key)!;

    private static RandomMatch Match(params BuffDefinition[] cards)
    {
        var match = new RandomMatch(cards, _ => { }, () => 0, roundCoupons: 100);
        match.Start();
        match.ObservePlayer(new("t", "T", 2));
        match.ObservePlayer(new("ct", "CT", 3));
        match.BeginRound(1, ["t", "ct"]);
        return match;
    }

    [Fact]
    public void Free_repeatables_have_only_the_confirmed_weights_and_stack_across_rounds()
    {
        var life = Card(RandomCatalog.InfiniteLife);
        var glass = Card(RandomCatalog.InfiniteGlass);
        var plain = Card(RandomCatalog.Reload);
        Assert.Equal((2d, 1.5d), (life.DrawWeight, glass.DrawWeight));
        Assert.All(new[] { life, glass }, card => { Assert.True(card.Repeatable); Assert.Equal(0, card.Cost); });
        Assert.Equal(plain, RandomThirdRules.WeightedCard([plain, life, glass], .21));
        Assert.Equal(life, RandomThirdRules.WeightedCard([plain, life, glass], .22 + .01));
        Assert.Equal(glass, RandomThirdRules.WeightedCard([plain, life, glass], .68));
        var match = Match(life, glass, plain);
        var before = match.View("t", true)!;
        Assert.True(match.Purchase("t", life.Key, before.Revision, true).Success);
        var bought = match.View("t", true)!;
        Assert.Equal(before.Coupons, bought.Coupons);
        Assert.False(match.Purchase("t", glass.Key, bought.Revision, true).Success);
        match.EndRound(1);
        match.BeginRound(2, ["t"]);
        Assert.True(match.Purchase("t", life.Key, match.View("t", true)!.Revision, true).Success);
        Assert.Equal(2, match.Level("t", life.Key));
    }

    [Fact]
    public void Duel_seals_effective_levels_without_removing_cards_and_two_domains_cancel()
    {
        var domain = Card(RandomCatalog.DuelDomain);
        var life = Card(RandomCatalog.InfiniteLife);
        var match = Match(domain, life);
        Assert.True(match.DebugChange(new("give", "t", domain.Key)).Success);
        Assert.True(match.DebugChange(new("give", "ct", life.Key)).Success);
        Assert.Equal("ct", match.SetDuelDomain("t", "ct"));
        Assert.Null(match.SetDuelDomain("t", "ct"));
        Assert.Equal(0, match.Level("ct", life.Key));
        Assert.Contains(match.Owned("ct"), card => card.Key == life.Key);
        Assert.True(match.DebugChange(new("give", "ct", domain.Key)).Success);
        Assert.Null(match.SetDuelDomain("t", "ct"));
        Assert.False(match.IsSealed("ct"));
        Assert.Equal(1, match.Level("ct", life.Key));
        Assert.Equal(1, match.Level("t", domain.Key));
    }

    [Fact]
    public void Old_era_is_global_once_and_both_temporary_cards_expire_at_round_end()
    {
        var era = Card(RandomCatalog.OldEra);
        var half = Card(RandomCatalog.HalfLife);
        var match = Match(era, half);
        var before = match.View("ct", true)!;
        Assert.True(match.SetLock("ct", era.Key, before.Revision, true).Success);
        Assert.True(match.Purchase("t", era.Key, match.View("t", true)!.Revision, true).Success);
        var other = match.View("ct", true)!;
        Assert.Empty(other.LockedKey);
        Assert.DoesNotContain(other.Offers, card => card.Key == era.Key);
        Assert.True(match.Purchase("ct", half.Key, other.Revision, true).Success);
        Assert.Equal(1, match.Level("t", era.Key));
        match.EndRound(1);
        match.BeginRound(2, ["t", "ct"]);
        Assert.Equal(0, match.Level("t", era.Key));
        Assert.Equal(0, match.Level("ct", half.Key));
        Assert.DoesNotContain(match.View("t", true)!.Offers, card => card.Key == era.Key);
        Assert.Contains(match.View("t", true)!.Offers, card => card.Key == half.Key);
    }

    [Fact]
    public void Lifegain_and_glass_apply_current_value_and_allow_above_200_until_500()
    {
        Assert.Equal(290, RandomAttributes.MaxHealth(100, true, 5, 6));
        Assert.Equal(500, RandomAttributes.MaxHealth(450, true, 5, 6, lifeStacks: 5));
        Assert.Equal(180, RandomAttributes.MaxHealth(200, false, 0, glassStacks: 2));
        Assert.Equal(1.050625f, RandomThirdRules.GlassDamage(2), 5);
        Assert.Equal(16384, RandomThirdRules.HalveUp(32768));
        Assert.Equal(15001, RandomThirdRules.HalveUp(30001));
        Assert.Equal(1, RandomThirdRules.HalveUp(1));
        Assert.Equal(25f, RandomThirdRules.OldEraDamage(100, false));
        Assert.Equal(200f, RandomThirdRules.OldEraDamage(500, true));
        Assert.Equal(0.25f, RandomThirdRules.ArmyReduction(8));
        Assert.Equal(76, RandomThirdRules.PearlHealth(101));
        Assert.Equal(1, RandomThirdRules.PearlHealth(1));
    }
}
