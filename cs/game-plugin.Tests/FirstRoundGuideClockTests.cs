using CaorenCup.Contracts;
using CaorenCup.Core;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class FirstRoundGuideClockTests
{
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
        clock.Begin(new("match", "competitive"), 10);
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
        clock.Begin(new("first", "competitive"), 0);
        var oldSequence = clock.ViewFor(11)!.Sequence;
        Assert.Null(clock.Update(120, [11, 22]));
        Assert.False(clock.IsOpen);
        Assert.False(clock.Acknowledge(11, oldSequence, 120));
        Assert.Null(clock.Begin(new("first", "competitive"), 121));
        Assert.Equal(241f, clock.Begin(new("next", "chaos"), 121));
        Assert.False(clock.Acknowledge(11, oldSequence, 122));
        Assert.Equal("chaos", clock.ViewFor(11)!.ModeId);
    }
}
