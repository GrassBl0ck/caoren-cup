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
    public void Optional_card_weights_do_not_depend_on_retired_cards()
    {
        var plain = Card(RandomCatalog.Reload);
        var heavier = plain with { Key = "weighted-future", DrawWeight = 2 };
        Assert.Equal(plain, RandomThirdRules.WeightedCard([plain, heavier], .30));
        Assert.Equal(heavier, RandomThirdRules.WeightedCard([plain, heavier], .35));
    }

    [Fact]
    public void Duel_seals_effective_levels_without_removing_cards_and_two_domains_cancel()
    {
        var domain = Card(RandomCatalog.DuelDomain);
        var life = Card(RandomCatalog.Hardy);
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
    public void Ordinary_health_caps_at_500_and_temporary_card_math_stays_exact()
    {
        Assert.Equal(290, RandomAttributes.MaxHealth(100, true, 5, 6));
        Assert.Equal(500, RandomAttributes.MaxHealth(450, true, 5, 6));
        Assert.Equal(80, RandomAttributes.MaxHealth(200, false, 0, ant: true));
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
