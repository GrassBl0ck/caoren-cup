using CaorenCup.Contracts;
using CaorenCup.Gamemodes.Random;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class RandomHistoryFactTests
{
    [Theory]
    [InlineData("bounce_missile", "redirects", 1, "反弹改向", "次")]
    [InlineData("grenade_reserve", "expandedOpenings", 1, "开战已下发扩容", "轮")]
    [InlineData("smoke_haste", "hasteEntries", 1, "持牌进烟", "次")]
    [InlineData("ant", "smallOpenings", 1, "缩身开战", "轮")]
    [InlineData("half_life", "healthHalvings", 3, "生命上限减半", "次")]
    [InlineData("magazine_repeat", "refillBullets", 25, "空匣补弹", "发")]
    [InlineData("blind_monk", "soundEchoes", 1, "生成声音残影", "次")]
    [InlineData("duel_domain", "duelRestored", 17, "对决实际回血", "点")]
    [InlineData("flash_retaliation", "returnFlashes", 2, "生成返闪", "颗")]
    [InlineData("knife_accel", "knifeBoosts", 1, "空挥加速生效", "次")]
    public void Observations_are_reported_without_awards_or_balance_changes(
        string key, string metric, int amount, string label, string unit)
    {
        const string owner = "76561198000000001";
        const string other = "76561198000000002";
        var definition = RandomCatalog.Cards.Single(c => c.Key == key);
        var match = new RandomMatch([definition], shuffle: _ => { }, roundCoupons: 40);
        var book = new MatchBook(new Random(29));
        book.Start("random");
        MatchReview? captured = null;
        void Capture(MatchReview review)
        {
            if (review.Match == book.Match) captured = review;
        }
        MatchJournal.Report += Capture;
        try
        {
            match.Start();
            match.ObservePlayer(new(owner, "甲", 2));
            match.ObservePlayer(new(other, "乙", 3));
            Assert.True(match.BeginRound(1, [owner, other]));
            var view = match.View(owner, true)!;
            Assert.True(match.Purchase(owner, key, view.Revision, true).Success);
            match.RecordObservedFact(owner, key, metric, 99); // Still trading.
            Assert.True(match.EndFreeze());
            var before = match.Contribution(owner, key);
            var balance = match.View(owner, false)!.Coupons;
            match.RecordObservedFact(other, key, metric, 100);
            match.RecordObservedFact(owner, key, metric, -1);
            match.RecordObservedFact(owner, key, metric, 0);
            Assert.Equal(before, match.Contribution(owner, key));
            Assert.Equal("", match.Contribution(other, key).Text);
            match.RecordObservedFact(owner, key, metric, amount);
            Assert.Equal(before.Weight, match.Contribution(owner, key).Weight);
            Assert.Equal(balance, match.View(owner, false)!.Coupons);
            Assert.True(match.EndRound(1, 2));
            Assert.True(book.Submit(match.LastReport!, _ => []));
            Assert.False(book.Submit(match.LastReport!, _ => []));
            var player = captured!.Latest.Report.Players.Single(p => p.Id == owner);
            var card = Assert.Single(player.Cards);
            Assert.Equal(amount, card.Evidence![metric]);
            Assert.Contains($"{label} {amount} {unit}", card.Contribution);
            Assert.False(card.Core);
            Assert.Equal(0, player.Damage);
            Assert.Equal(0, player.Kills);
            Assert.All(match.Statements(), row => Assert.True(row.Balanced));
            match.RecordObservedFact(owner, key, metric, 99);
            Assert.Equal(amount, card.Evidence[metric]);
            match.Stop();
            Assert.Equal("", match.Contribution(owner, key).Text);
        }
        finally { MatchJournal.Report -= Capture; }
    }

    [Fact]
    public void Halvings_only_count_actual_decreases_even_after_time_skips()
    {
        var life = new CaorenCupRandomPlugin.RoundHealth(RandomCatalog.HalfLife, 9, 0, 5);
        Assert.Equal(9, life.Advance(1, 0, 0));
        Assert.Equal(0, life.AppliedHalvings);
        Assert.Equal(2, life.Advance(9, 0, 15));
        Assert.Equal(3, life.AppliedHalvings);
        Assert.Equal(1, life.Advance(2, 0, 40));
        Assert.Equal(1, life.AppliedHalvings);
        Assert.Equal(1, life.Advance(1, 0, 45));
        Assert.Equal(0, life.AppliedHalvings);
        var other = new CaorenCupRandomPlugin.RoundHealth(RandomCatalog.OldEra, 1500, 0, 5);
        Assert.Equal(1500, other.Advance(1, 0, 45));
        Assert.Equal(0, other.AppliedHalvings);
    }
}
