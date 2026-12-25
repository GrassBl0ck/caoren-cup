using CaorenCup.Contracts;
using CaorenCup.Gamemodes.Random;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class HistoryCaptureTests
{
    [Fact]
    public void SettledBuildRetainsOpeningCardsAndIndependentEvidenceAcrossRounds()
    {
        const string id = "76561198000000001";
        var game = new RandomMatch(RandomCatalog.Cards.Where(card => card.Key == "extra_jump").ToArray(), roundCoupons: 20);
        var book = new MatchBook();
        book.Start("random");
        var saved = new List<RoundReview>();
        void Save(MatchReview review)
        {
            if (review.Match == book.Match) saved.Add(review.Latest);
        }
        MatchJournal.Report += Save;
        try
        {
            game.Start();
            for (int n = 1; n <= 24; n++)
            {
                int side = n <= 12 ? 2 : 3;
                game.ObservePlayer(new RandomPlayerIdentity(id, "玩家", side));
                Assert.True(game.BeginRound(n, [id]));
                game.ObservePlayer(new RandomPlayerIdentity(id, "玩家", side));
                if (n <= 2)
                    Assert.True(game.Purchase(id, "extra_jump", game.View(id, true)!.Revision, true).Success);
                Assert.True(game.EndFreeze());
                game.Combat(id, "casts", 1, "extra_jump");
                Assert.True(game.EndRound(n, side));
                Assert.True(book.Submit(game.LastReport!, _ => []));
                Assert.False(book.Submit(game.LastReport!, _ => []));
            }
        }
        finally { MatchJournal.Report -= Save; }

        Assert.Equal(24, saved.Count);
        Assert.Equal(24, book.Review!.TeamA);
        var first = Assert.Single(saved[0].Report.Players);
        var last = Assert.Single(saved[^1].Report.Players);
        Assert.Equal(1, first.OpeningBuild!["extra_jump"][0]);
        Assert.Equal(2, last.OpeningBuild!["extra_jump"][0]);
        Assert.Single(first.Trades);
        Assert.Empty(last.Trades);
        Assert.Equal(1, Assert.Single(first.Cards).Evidence!["casts"]);
        Assert.Equal(24, Assert.Single(last.Cards).Evidence!["casts"]);
        Assert.All(game.Statements(), row => Assert.True(row.Balanced));
    }
}
