using CaorenCup.Contracts;
using CaorenCup.Core;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class FirstRoundGuideClockTests
{
    [Fact]
    public void Only_the_six_special_modes_offer_a_guide()
    {
        foreach (var id in new[] { "unbalanced", "chaos", "undercover", "random", "ability", "infection" })
            Assert.True(CaorenCupFirstRoundGuideAccess.SupportsMode(id), id);
        foreach (var id in new[] { "competitive", "duel", "rush", "warmup", "deathmatch", "unknown" })
            Assert.False(CaorenCupFirstRoundGuideAccess.SupportsMode(id), id);
    }

    [Fact]
    public void Infection_timeout_does_not_add_an_extra_ready_window()
    {
        var match = new FirstRoundGuideMatch("infection-match", "infection");
        var clock = new FirstRoundGuideClock();
        Assert.Equal(125f, clock.UpdateInfection(match, 5, [1, 2, 3]));
        Assert.True(clock.InfectionWaiting(match.MatchId));
        Assert.Null(clock.UpdateInfection(match, 125, [1, 2, 3]));
        Assert.False(clock.InfectionWaiting(match.MatchId));
        Assert.Null(clock.ViewFor(1));
    }

    [Fact]
    public void Infection_waits_for_three_and_the_entire_ready_countdown_even_after_native_freeze_ends()
    {
        var clock = new FirstRoundGuideClock();
        var match = new FirstRoundGuideMatch("a", "infection");
        Assert.True(clock.InfectionWaiting("a"));
        Assert.Null(clock.UpdateInfection(match, 0, [1, 2]));
        Assert.Null(clock.ViewFor(1));
        Assert.Equal(150f, clock.UpdateInfection(match, 30, [1, 2, 3]));
        clock.EndNativeFreeze();
        var sequence = clock.ViewFor(1)!.Sequence;
        Assert.True(clock.Acknowledge(1, sequence, 31));
        Assert.True(clock.Acknowledge(2, sequence, 32));
        Assert.Null(clock.UpdateInfection(match, 32, [1, 2]));
        Assert.True(clock.Acknowledge(3, sequence, 35));
        Assert.Equal(55f, clock.UpdateInfection(match, 35, [1, 2, 3]));
        Assert.Null(clock.UpdateInfection(match, 54, [1, 2, 3, 4]));
        Assert.True(clock.InfectionWaiting("a"));
        Assert.Null(clock.UpdateInfection(match, 55, [1, 2, 3]));
        Assert.False(clock.InfectionWaiting("a"));
        Assert.Null(clock.UpdateInfection(match, 56, [1, 2, 3]));
        Assert.False(clock.IsOpen);
        Assert.True(clock.InfectionWaiting("b"));
    }

    [Theory]
    [InlineData(40f, 60f)]
    [InlineData(112f, 132f)]
    public void All_online_participants_set_twenty_seconds_once(float acknowledgedAt, float expectedDeadline)
    {
        var clock = new FirstRoundGuideClock();
        Assert.Equal(120f, clock.Begin(new("match", "random"), 0));
        Assert.True(clock.HoldsRoundPresentation("random"));
        Assert.False(clock.HoldsRoundPresentation("chaos"));
        var sequence = clock.ViewFor(11)!.Sequence;
        Assert.True(clock.Acknowledge(11, sequence, acknowledgedAt));
        Assert.Null(clock.Update(acknowledgedAt, [11, 22]));
        Assert.Null(clock.ViewFor(11));
        Assert.True(clock.Acknowledge(22, sequence, acknowledgedAt));
        Assert.Equal(expectedDeadline, clock.Update(acknowledgedAt, [11, 22]));
        Assert.Null(clock.Update(acknowledgedAt + 1, [11, 22]));
        Assert.Equal(expectedDeadline, clock.Deadline);
        Assert.False(clock.HoldsRoundPresentation("random"));
    }

    [Fact]
    public void Spectators_do_not_block_and_a_disconnected_participant_stops_counting()
    {
        var clock = new FirstRoundGuideClock();
        clock.Begin(new("match", "unbalanced"), 10);
        var sequence = clock.ViewFor(11)!.Sequence;
        Assert.True(clock.Acknowledge(11, sequence, 30));
        Assert.NotNull(clock.ViewFor(77));
        Assert.Null(clock.Update(30, [11, 22]));
        Assert.Null(clock.Update(31, []));
        Assert.Equal(52f, clock.Update(32, [11]));
    }

    [Fact]
    public void A_web_match_ignores_unrostered_viewers_even_if_they_are_in_the_playing_teams()
    {
        var clock = new FirstRoundGuideClock();
        var roster = new HashSet<ulong> { 11, 22 };
        clock.Begin(new("match", "ability") { ParticipantRoster = roster }, 0);
        var sequence = clock.ViewFor(11)!.Sequence;

        Assert.True(clock.Acknowledge(99, sequence, 30));
        Assert.Null(clock.Update(40, [11, 22, 99], roster));
        Assert.True(clock.Acknowledge(11, sequence, 42));
        Assert.Equal(65, clock.Update(45, [11, 99, 100], roster));
        Assert.NotNull(clock.ViewFor(100));
    }

    [Fact]
    public void Arrivals_before_completion_count_but_cannot_restart_the_twenty_seconds_afterwards()
    {
        var clock = new FirstRoundGuideClock();
        clock.Begin(new("match", "random"), 0);
        var sequence = clock.ViewFor(11)!.Sequence;
        Assert.True(clock.Acknowledge(11, sequence, 15));
        Assert.Null(clock.Update(15, [11, 22]));
        Assert.NotNull(clock.ViewFor(33));
        Assert.True(clock.Acknowledge(22, sequence, 20));
        Assert.Null(clock.Update(20, [11, 22, 33]));
        Assert.True(clock.Acknowledge(33, sequence, 25));
        Assert.Equal(45, clock.Update(25, [11, 22, 33]));
        Assert.Null(clock.Update(30, [11, 22, 33, 44]));
        Assert.NotNull(clock.ViewFor(44));
        Assert.Equal(45, clock.Deadline);
    }

    [Fact]
    public void Timeout_ends_the_guide_and_same_match_cannot_reopen_it()
    {
        var clock = new FirstRoundGuideClock();
        clock.Begin(new("first", "unbalanced"), 0);
        var oldSequence = clock.ViewFor(11)!.Sequence;
        Assert.Null(clock.Update(120, [11, 22]));
        Assert.False(clock.IsOpen);
        Assert.False(clock.Acknowledge(11, oldSequence, 120));
        Assert.Null(clock.Begin(new("first", "unbalanced"), 121));
        Assert.Equal(241f, clock.Begin(new("next", "chaos"), 121));
        Assert.False(clock.Acknowledge(11, oldSequence, 122));
        Assert.Equal("chaos", clock.ViewFor(11)!.ModeId);
    }
}
