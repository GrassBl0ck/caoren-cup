using System.Numerics;
using CaorenCup.Contracts;
using CaorenCup.Gamemodes.Random;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class RandomSecondBatchTests
{
    private static readonly BuffDefinition BlackHole = new("black_hole", "S-13", "末日黑洞", "战术", "", "", 1, 1)
        { Active = true, Quality = "S" };
    private static readonly BuffDefinition Spare = new("spare", "D-99", "备用", "战术", "", "", 1, 1);

    [Fact]
    public void BlackHoleSpendsOneUsePerLogicalTeamAndRemovesItsCardsAndOffers()
    {
        var match = new RandomMatch([BlackHole, Spare], _ => { }, () => 0);
        match.Start();
        string[] players = ["caster", "teammate", "waiting", "opponent"];
        foreach (var id in players) match.ObservePlayer(new RandomPlayerIdentity(id, id, id == "opponent" ? 3 : 2));
        Assert.True(match.BeginRound(1, players));
        foreach (var id in new[] { "caster", "teammate", "opponent" })
            Assert.True(match.Purchase(id, BlackHole.Key, match.View(id, true)!.Revision, true).Success);
        Assert.True(match.SetLock("waiting", BlackHole.Key, match.View("waiting", true)!.Revision, true).Success);

        bool Activate(string id, bool succeeds = true) =>
            match.TryActivateBlackHole(id, () => succeeds);

        Assert.False(Activate("caster", false));
        Assert.Single(match.View("caster", true)!.ActiveBindings);
        Assert.True(Activate("caster"));
        Assert.Empty(match.View("teammate", true)!.ActiveBindings);
        Assert.Empty(match.View("waiting", true)!.LockedKey);
        Assert.DoesNotContain(match.View("waiting", true)!.Offers, x => x.Key == BlackHole.Key);
        Assert.False(Activate("teammate"));
        Assert.Single(match.View("opponent", true)!.ActiveBindings);

        match.EndRound(1);
        foreach (var id in players) match.ObservePlayer(new RandomPlayerIdentity(id, id, id == "opponent" ? 2 : 3));
        Assert.True(match.BeginRound(13, players));
        Assert.DoesNotContain(match.View("waiting", true)!.Offers, x => x.Key == BlackHole.Key);
        Assert.True(Activate("opponent"));
        foreach (var id in players)
        {
            Assert.Empty(match.View(id, true)!.ActiveBindings);
            Assert.DoesNotContain(match.View(id, true)!.Offers, x => x.Key == BlackHole.Key);
        }
    }

    [Theory]
    [InlineData(1, 5)]
    [InlineData(2, 8)]
    [InlineData(3, 13)]
    public void BlindMaskCoversExactLevelShareAndChanges(int level, int tiles)
    {
        var random = new System.Random(82);
        var layouts = Enumerable.Range(0, 20).Select(_ => RandomSecondBatchRules.BlindMask(level, random)).ToArray();
        Assert.All(layouts, mask =>
        {
            Assert.Equal(tiles, BitOperations.PopCount(mask));
            Assert.InRange(mask, 1u, (1u << 20) - 1);
        });
        Assert.True(layouts.Distinct().Count() > 1);
    }

    [Theory]
    [InlineData(110.01f, 110f, 110)]
    [InlineData(110f, 109.99f, 0)]
    [InlineData(20.01f, 19.99f, 20)]
    [InlineData(11f, 10f, 10)]
    [InlineData(0.01f, 0f, 0)]
    public void InsightTriggersOnlyOnAnElapsedPositiveMultiple(float before, float after, int pulse) =>
        Assert.Equal(pulse, RandomSecondBatchRules.VisionThreshold(before, after));

    [Fact]
    public void DashCanBeRepeatedWithCooldownAndBlockedDashDoesNotSpendIt()
    {
        var dash = new BuffDefinition(RandomCatalog.QuickDash, "B-21", "快速突进", "机动", "", "", 3, 1)
            { Active = true, Quality = "B" };
        var match = new RandomMatch([dash], _ => { }, () => 0);
        match.Start();
        Assert.True(match.BeginRound(1, ["p"]));
        Assert.True(match.Purchase("p", dash.Key, match.View("p", true)!.Revision, true).Success);
        Assert.True(match.TryReserve("p", dash.Key, int.MaxValue, 3, 0, out var blocked));
        Assert.False(match.Complete(blocked, () => false, 0));
        Assert.True(match.TryUse("p", dash.Key, int.MaxValue, 3, 0));
        Assert.False(match.TryUse("p", dash.Key, int.MaxValue, 3, 2.99));
        Assert.True(match.TryUse("p", dash.Key, int.MaxValue, 3, 3));
    }
}
