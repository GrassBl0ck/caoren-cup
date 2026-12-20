using CaorenCup.Gamemodes.Random;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class RandomLevelIndexTests
{
    [Fact]
    public void DefaultCatalogResolvesKeysExactlyAndReadsLiveOwnership()
    {
        var match = new RandomMatch();
        match.Start();
        match.ObservePlayer(new("a", "A", 2));
        match.ObservePlayer(new("b", "B", 2));
        match.ObservePlayer(new("c", "C", 3));
        match.BeginRound(1, ["a", "b", "c"]);

        Assert.True(match.DebugChange(new("give", "a", RandomCatalog.Hardy)).Success);
        Assert.Equal(1, match.Level("a", RandomCatalog.Hardy));
        Assert.Equal(0, match.Level("a", RandomCatalog.Hardy.ToUpperInvariant()));
        Assert.Equal(0, match.Level("a", "unknown"));
        Assert.True(match.DebugChange(new("give", "a", RandomCatalog.TeamRescue)).Success);
        Assert.Equal(1, match.Level("b", RandomCatalog.TeamRescue));
        Assert.Equal(0, match.Level("c", RandomCatalog.TeamRescue));
        Assert.True(match.DebugChange(new("remove", "a", RandomCatalog.TeamRescue)).Success);
        Assert.Equal(0, match.Level("b", RandomCatalog.TeamRescue));
        match.Stop();
        Assert.Equal(0, match.Level("a", RandomCatalog.Hardy));
    }

    [Fact]
    public void CallerProvidedCatalogIsNotAssumedToBeImmutable()
    {
        var cards = RandomCatalog.Cards.ToList();
        var match = new RandomMatch(cards);
        match.Start();
        match.ObservePlayer(new("a", "A", 2));
        match.BeginRound(1, ["a"]);
        Assert.True(match.DebugChange(new("give", "a", RandomCatalog.Hardy)).Success);
        Assert.Equal(1, match.Level("a", RandomCatalog.Hardy));
        cards.RemoveAll(card => card.Key == RandomCatalog.Hardy);
        Assert.Equal(0, match.Level("a", RandomCatalog.Hardy));
    }
}