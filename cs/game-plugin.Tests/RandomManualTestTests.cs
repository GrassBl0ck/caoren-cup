using CaorenCup.Gamemodes.Random;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class RandomManualTestTests
{
    [Theory]
    [InlineData("B-21", RandomManualTestRoute.Activate)]
    [InlineData("D-1", RandomManualTestRoute.Effect)]
    [InlineData("B-19", RandomManualTestRoute.Attributes)]
    [InlineData("S-15", RandomManualTestRoute.Native)]
    [InlineData("B-25", RandomManualTestRoute.Effect)]
    [InlineData("A-27", RandomManualTestRoute.Effect)]
    [InlineData("A-22", RandomManualTestRoute.Activate)]
    public void Test_uses_the_real_runtime_path_for_the_selected_card(string card, RandomManualTestRoute expected)
    {
        var plan = RandomManualTestPlan.For(RandomCatalog.Find(card)!);
        Assert.Equal(expected, plan.Route);
        Assert.False(string.IsNullOrWhiteSpace(plan.Instruction));
    }

    [Fact]
    public void All_live_cards_have_a_test_route_and_actionable_instruction()
    {
        Assert.All(RandomCatalog.Cards, card =>
        {
            var plan = RandomManualTestPlan.For(card);
            Assert.False(string.IsNullOrWhiteSpace(plan.Instruction), card.Key);
            if (card.Active) Assert.Equal(RandomManualTestRoute.Activate, plan.Route);
        });
    }

    [Theory]
    [InlineData(false, true, true, 1, 3, 3)]
    [InlineData(true, false, true, 1, 3, 3)]
    [InlineData(true, true, false, 1, 3, 3)]
    [InlineData(true, true, true, 0, 3, 3)]
    [InlineData(true, true, true, 1, 3, 4)]
    public void Test_rejects_invalid_phase_dead_or_unowned_target_and_stale_selection(bool running,
        bool combat, bool alive, int ownedLevel, long expectedRevision, long actualRevision)
    {
        Assert.NotNull(RandomManualTestPlan.Denial(running, combat, alive, ownedLevel, expectedRevision, actualRevision));
    }

    [Fact]
    public void Ready_target_can_test_from_menu_or_console()
    {
        Assert.Null(RandomManualTestPlan.Denial(true, true, true, 2, 3, 3));
        Assert.Null(RandomManualTestPlan.Denial(true, true, true, 2, 0, 3));
    }
}
