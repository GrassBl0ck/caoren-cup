using CaorenCup.Contracts;
using CaorenCup.Features.InGameMenu;
using CaorenCup.Gamemodes.Random;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class RandomSeasonTests
{
    public static IEnumerable<object[]> Keys => RandomCatalog.Cards.Select(card => new object[] { card.DisplayId });

    [Theory]
    [MemberData(nameof(Keys))]
    public void Every_live_card_can_be_acquired_read_and_cleaned_up(string displayId)
    {
        var card = RandomCatalog.Find(displayId)!;
        var match = new RandomMatch([card], roundCoupons: 20);
        match.Start();
        match.ObservePlayer(new("p", "玩家", 2));
        match.ObservePlayer(new("q", "队友", 2));
        long paid = 0;
        for (int level = 1; level <= card.MaxLevel; level++)
        {
            match.BeginRound(level, ["p", "q"]);
            var before = match.View("p", true)!;
            var offer = Assert.Single(before.Offers);
            Assert.Equal(level, offer.Level);
            Assert.Equal(card.Key, offer.Key);
            int cost = level == 1 ? card.Cost : card.Quality switch { "B" => 2, "A" => 3, _ => 5 };
            Assert.Equal(cost, offer.Cost);
            var description = RandomMenuPresentation.OfferDescription(offer, before.Owned, RandomDescriptionMode.Detailed);
            if (level == 1) Assert.DoesNotContain("→", description);
            else
            {
                Assert.Contains("→", description);
                var pages = RandomMenuWarmup.OfferPages(description, RandomDescriptionMode.Detailed);
                var runs = pages.SelectMany(page => page.Lines).SelectMany(line => line).ToArray();
                Assert.Contains(runs, run => run.Previous);
                Assert.Contains(runs, run => run.Number && !run.Previous);
            }
            Assert.True(match.Purchase("p", card.Key, before.Revision, true).Success);
            var after = match.View("p", true)!;
            Assert.Equal(before.Coupons - cost, after.Coupons);
            Assert.Equal(card.Active ? 1 : 0, after.ActiveBindings.Count);
            Assert.Equal(card.Scope == "团队" ? level : 0, match.Level("q", card.Key));
            Assert.Empty(after.Offers);
            if (card.Scope == "个人")
            {
                Assert.True(match.UndoPurchase("p", card.Key, after.Revision, true).Success);
                var undone = match.View("p", true)!;
                Assert.Equal(before.Coupons, undone.Coupons);
                Assert.Equal(before.Offers, undone.Offers);
                Assert.Equal(before.ActiveBindings, undone.ActiveBindings);
                Assert.True(match.Purchase("p", card.Key, undone.Revision, true).Success);
                paid += cost;
                Assert.Equal((paid + 1) / 2, Assert.Single(match.View("p", true)!.Owned).SaleCouponDelta);
            }
            else
            {
                Assert.False(match.UndoPurchase("p", card.Key, after.Revision, true).Success);
                Assert.Empty(match.View("q", true)!.ActiveBindings);
            }
            Assert.True(match.EndRound(level));
            Assert.Equal(cost, match.Statements().Last(row => row.PlayerId == "p").Spent);
        }
        Assert.All(match.Statements(), row => Assert.True(row.Balanced));
        match.Stop();
        match.Start();
        match.BeginRound(1, ["p", "q"]);
        Assert.Empty(match.Statements());
        Assert.Empty(match.View("p", true)!.Owned);
        Assert.Empty(match.View("q", true)!.Owned);
    }

    [Fact]
    public void Two_players_twenty_four_rounds_reconcile_independently_including_disconnect_and_halftime()
    {
        var blue = RandomCatalog.Cards.Where(c => c.Quality == "B" && c.MaxLevel == 3).ToArray();
        var match = new RandomMatch(blue, shuffle: _ => { }, roll: () => 0);
        match.Start();
        var players = new[] { "p", "q" };
        var balances = new Dictionary<string, int> { ["p"] = 0, ["q"] = 0 };
        var money = new Dictionary<string, int> { ["p"] = 0, ["q"] = 0 };
        int serial = 0;
        for (int round = 1; round <= 24; round++)
        {
            int team = round <= 12 ? 2 : 3;
            string[] present = round is 6 or 12 ? ["p"] : players;
            foreach (var id in present) match.ObservePlayer(new(id, id, team));
            Assert.True(match.BeginRound(round, present));
            Assert.False(match.BeginRound(round, present));
            var opening = new Dictionary<string, int>(balances);
            foreach (var id in present)
            {
                RandomPlayerView View() => match.View(id, true)!;
                balances[id] += 4;
                Assert.Equal(balances[id], View().Coupons);
                if (round == 1)
                {
                    var key = View().Offers[0].Key;
                    Assert.True(match.Purchase(id, key, View().Revision, true).Success);
                    balances[id] -= 3;
                }
                if (round % 4 == 0)
                {
                    Assert.Equal(35, RandomMatch.FreezeSeconds(round));
                    string key = View().DirectedOffers.First().Key;
                    Assert.True(match.DirectedUpgrade(id, key, View().Revision, true).Success);
                    Assert.True(match.UndoPurchase(id, key, View().Revision, true).Success);
                    Assert.True(match.DirectedUpgrade(id, key, View().Revision, true).Success);
                    Assert.False(match.DirectedUpgrade(id, key, View().Revision, true).Success);
                    balances[id] -= 3;
                }
                else if (round is 3 or 11 or 19)
                {
                    var toGrow = View().Offers.First(c => c.MaxLevel > 1 && match.Level(id, c.Key) == 0);
                    Assert.True(match.Purchase(id, toGrow.Key, View().Revision, true).Success);
                    balances[id] -= 3;
                }
                if (round > 1)
                {
                    int amount = 0;
                    Assert.True(match.Exchange(id, View().Revision, true, n => (amount = n) <= money[id]).Success);
                    Assert.Equal(500, amount);
                    money[id] -= amount;
                    balances[id]++;
                }
                if (round == 9)
                {
                    var item = View().Owned.First(c => c.Key == "extra_jump");
                    Assert.True(match.Sell(id, item.Key, View().Revision, true).Success);
                    balances[id] += 5; // 3 + 3 + 3, rounded once.
                }
            }
            Assert.True(match.EndFreeze());
            foreach (string id in present)
            {
                RandomPlayerView View() => match.View(id, false)!;
                Assert.Empty(View().Offers);
                var hit = new RoundEventId(match.RoundId, RoundEventKind.Damage, ++serial);
                Assert.True(match.RecordCombat(hit, id, "enemy", 20));
                Assert.False(match.RecordCombat(hit, id, "enemy", 20));
                var award = id == "p" ? RandomPerformanceEvent.Kill : RandomPerformanceEvent.Assist;
                match.AwardPerformance(id, award, "first");
                match.ObservePlayer(new(id, "重连", team));
                Assert.Equal(0, match.AwardPerformance(id, award, "first").Awarded);
                match.AwardPerformance(id, RandomPerformanceEvent.Death, "second");
                match.AwardPerformance(id, RandomPerformanceEvent.Plant, "plant");
                match.AwardPerformance(id, RandomPerformanceEvent.Defuse, "defuse");
                balances[id] += 4;
                Assert.Equal(4, View().PerformanceCoupons);
                Assert.Equal(balances[id], View().Coupons);
                money[id] = RandomRoundCash.EndBalance(money[id], 16000);
            }
            int winner = round % 2 == 0 ? team : 5 - team;
            Assert.True(match.EndRound(round, winner));
            Assert.False(match.EndRound(round, winner));
            foreach (var id in players)
            {
                var row = match.Statements().Single(x => x.Round == round && x.PlayerId == id);
                Assert.Equal(opening[id], row.Opening);
                Assert.Equal(balances[id], row.Closing);
                Assert.True(row.Balanced);
                Assert.Equal(present.Contains(id) ? 4 : 0, row.Base);
            }
        }
        Assert.False(match.BeginRound(25, players));
        Assert.Equal(48, match.Statements().Count);
        Assert.Equal(480, match.Contributions("p")["damage"]);
        Assert.Equal(440, match.Contributions("q")["damage"]);
        match.Stop();
        Assert.Empty(match.Contributions("p"));
    }
}
