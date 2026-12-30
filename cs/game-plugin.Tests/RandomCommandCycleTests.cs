using CaotaiCup.Gamemodes.Random;
using Xunit;

namespace CaotaiCup.GamePlugin.Tests;

public sealed class RandomCommandCycleTests
{
    public static IEnumerable<object[]> Cards => RandomCatalog.Cards.Select(c => new object[] { c.Key });

    [Theory]
    [MemberData(nameof(Cards))]
    public void All_card_names_resolve_and_stale_admin_actions_cannot_touch_a_reissued_card(string key)
    {
        var card = RandomCatalog.Find(key)!;
        Assert.Same(card, RandomCatalog.Find(card.DisplayId.ToLowerInvariant()));
        Assert.Same(card, RandomCatalog.Find(card.Name));
        var match = new RandomMatch();
        match.Start();
        match.ObservePlayer(new("first", "甲", 2));
        match.ObservePlayer(new("other", "乙", 2));
        match.ObservePlayer(new("enemy", "丙", 3));
        match.BeginRound(1, ["first", "other", "enemy"]);
        var before = match.View("first", true)!;
        Assert.True(match.DebugChange(new("give", "first", key, 1, before.Revision)).Success);
        Assert.False(match.DebugChange(new("remove", "first", key, 1, before.Revision)).Success);
        Assert.Equal(1, match.Level("first", key));
        Assert.Equal(card.Scope == "团队" ? 1 : 0, match.Level("other", key));
        Assert.Equal(0, match.Level("enemy", key));
        var granted = match.View("first", true)!;
        if (card.Active)
        {
            var binding = Assert.Single(granted.ActiveBindings);
            Assert.Equal(1, binding.Slot);
            Assert.Equal(key, binding.Card.Key);
            Assert.Empty(match.View("other", true)!.ActiveBindings);
            Assert.True(match.SwapSlots("first", 1, 3, granted.Revision, true).Success);
            Assert.False(match.SwapSlots("first", 1, 3, granted.Revision, true).Success);
            Assert.Equal(3, Assert.Single(match.View("first", true)!.ActiveBindings).Slot);
            match.EndFreeze();
            Assert.True(match.TryReserve("first", key, 1, 1, 10, out var first));
            Assert.False(match.Complete(first, () => false, 10));
            Assert.True(match.TryReserve("first", key, 1, 1, 10, out var pending));
            Assert.True(match.DebugChange(new("remove", "first", key)).Success);
            Assert.False(match.Complete(pending, () => throw new Exception("obsolete effect"), 11));
            Assert.Empty(match.View("first", false)!.ActiveBindings);
        }
        else
        {
            Assert.True(match.DebugChange(new("remove", "first", key, 1, granted.Revision)).Success);
        }
        Assert.Equal(0, match.Level("first", key));
        Assert.Equal(0, match.Level("other", key));
        match.Stop();
        Assert.False(match.DebugChange(new("give", "first", key)).Success);
        match.Start();
        match.ObservePlayer(new("first", "甲", 2));
        match.BeginRound(1, ["first"]);
        Assert.False(match.DebugChange(new("give", "first", key, 1, before.Revision)).Success);
        Assert.Empty(match.View("first", true)!.Owned);
    }
}
