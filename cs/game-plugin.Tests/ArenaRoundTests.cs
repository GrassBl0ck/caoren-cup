using CaorenCup.Gamemodes.Chaos;
using System.Numerics;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class ArenaRoundTests
{
    [Theory]
    [InlineData(17, 2, true)]
    [InlineData(19, 1, false)]
    [InlineData(23, 2, true)]
    [InlineData(27, 1, false)]
    [InlineData(28, 1, false)]
    [InlineData(32, 1, false)]
    [InlineData(33, 1, false)]
    [InlineData(36, 1, false)]
    [InlineData(41, 3, true)]
    [InlineData(42, 1, true)]
    public void Each_life_scores_once_and_timed_result_cannot_be_overwritten(int id, int expected, bool personal)
    {
        var game = new ArenaScore(id);
        Assert.Equal(id == 41 ? 3 : 2, game.Wait);
        Assert.Equal(id == 41 ? 120 : 90, game.Duration);
        var hit = game.Death(9, 3, 2, false, true, true, true, true, true);
        Assert.True(hit.NewDeath);
        Assert.Equal(personal, hit.Award);
        Assert.Equal(expected, hit.Points);
        Assert.False(game.Death(9, 3, 2, false, true, true, true, true, true).NewDeath);
        Assert.Equal(expected, game.Terrorists);
        game.Spawn(9);
        Assert.True(game.Death(9, 3, 3, false, false, false, false, false, false).NewDeath);
        Assert.Equal(0, game.Counter);
        Assert.False(game.Finish(game.Duration - .01));
        Assert.True(game.Finish(game.Duration));
        Assert.Equal(2, game.Winner);
        Assert.False(game.Finish(game.Duration + 1));
        Assert.False(game.Death(3, 2, 3, false, true, true, true, true, true).NewDeath);
        Assert.Equal(2, game.Winner);
    }

    [Fact]
    public void Three_consecutive_heads_remove_miss_damage_only_during_the_eight_second_window()
    {
        Assert.Equal((40, 1, 0d), ArenaRound.Headshot(true, 0, 0, 0));
        Assert.Equal((40, 2, 0d), ArenaRound.Headshot(true, 1, 0, 1));
        Assert.Equal((-20, 0, 0d), ArenaRound.Headshot(false, 2, 0, 2));
        Assert.Equal((40, 0, 13d), ArenaRound.Headshot(true, 2, 0, 5));
        Assert.Equal((0, 0, 13d), ArenaRound.Headshot(false, 1, 13, 12.99));
        Assert.Equal((-20, 0, 13d), ArenaRound.Headshot(false, 0, 13, 13));
    }

    [Theory]
    [InlineData(17)]
    [InlineData(23)]
    public void Ordinary_kills_in_double_point_modes_still_count_once(int id)
    {
        var score = new ArenaScore(id);
        Assert.Equal(1, score.Death(2, 2, 3, false, false, false, false, false, false).Points);
        Assert.Equal(1, score.Counter);
        score.Spawn(2);
        Assert.Equal(2, score.Death(2, 2, 3, false, id == 17, id == 23, false, false, false).Points);
        Assert.Equal(3, score.Counter);
    }

    [Fact]
    public void Headshot_round_uses_net_points_including_negative_and_draw()
    {
        var score = new ArenaScore(42);
        Assert.Equal(-1, score.Death(1, 2, 2, true, false, false, false, false, false).Points);
        Assert.Equal(0, score.Death(2, 3, 2, false, false, false, false, false, false).Points);
        Assert.Equal(-1, score.Terrorists);
        Assert.Equal(1, score.Death(3, 3, 2, false, false, false, false, false, true).Points);
        Assert.True(score.Finish(90));
        Assert.Equal(0, score.Winner);
        var losing = new ArenaScore(42);
        losing.Death(5, 2, 2, true, false, false, false, false, false);
        losing.Finish(90);
        Assert.Equal(3, losing.Winner);
    }

    [Fact]
    public void Only_kings_are_worth_points_and_only_a_king_killing_a_king_gets_three()
    {
        var score = new ArenaScore(41);
        Assert.Equal(0, score.Death(1, 2, 3, false, false, false, false, true, false).Points);
        Assert.Equal(1, score.Death(2, 2, 3, false, false, false, true, false, false).Points);
        Assert.Equal(3, score.Death(3, 3, 2, false, false, false, true, true, false).Points);
        score.Finish(120);
        Assert.Equal(2, score.Winner);
    }

    [Fact]
    public void Volley_keeps_its_fuse_and_extreme_award_requires_a_last_half_second_strike()
    {
        var ball = new VolleyState(7, 100, 100);
        Assert.True(ball.Strike(2, 0));
        Assert.Equal(125, ball.Speed);
        Assert.Equal(130, ball.Damage, 3);
        for (var i = 0; i < 6; i++) ball.Strike(3 + i * .5, i);
        Assert.Equal(5, ball.Level);
        Assert.Equal(225, ball.Speed);
        Assert.Equal(250, ball.Damage);
        Assert.False(ball.Extreme);
        Assert.True(ball.Strike(6.5, 3));
        Assert.Equal(300, ball.Speed);
        Assert.True(ball.Extreme);
        Assert.Equal(3, ball.Bounces);
        Assert.False(ball.Strike(7, 5));
        Assert.Equal(7, ball.End);
    }

    [Fact]
    public void Decoy_intersects_during_one_tick_not_on_a_near_miss()
    {
        Vector3 min = new(-16, -16, 0), max = new(16, 16, 72);
        Assert.True(ArenaRound.CrossesHull(new(-40, 1, 10), new(40, 1, 10), min, max));
        Assert.False(ArenaRound.CrossesHull(new(-40, 22, 10), new(40, 22, 10), min, max));
        Assert.False(ArenaRound.CrossesHull(new(40, 1, 10), new(50, 1, 10), min, max));
    }

    [Fact]
    public void Arsenal_draws_avoid_last_five_and_collapse_kill_bursts_during_a_special()
    {
        var deck = new ArsenalDeck(new Random(17));
        Assert.True(deck.Rotate(0, false));
        Assert.False(deck.Rotate(7.9, false));
        var recent = new Queue<string>();
        recent.Enqueue(deck.Current);
        for (int i = 1; i <= 10; i++)
        {
            Assert.True(deck.Rotate(i + 7, true));
            Assert.DoesNotContain(deck.Current, recent);
            Assert.False(deck.Rotate(i + 7.9, true));
            recent.Enqueue(deck.Current);
            if (recent.Count > 5) recent.Dequeue();
        }
        Assert.True(deck.Special(17));
        Assert.False(deck.Rotate(24.99, true));
        Assert.True(deck.Rotate(25, false));
        Assert.False(deck.Special(25));
    }

    [Fact]
    public void Movement_caps_and_gravity_weights_match_the_rules()
    {
        Assert.Equal(new[] { 15, 25, 15, 20, 25 }, Enumerable.Range(0, 100)
            .GroupBy(ArenaPhysics.Gravity).Select(g => g.Count()));
        Assert.Equal(new[] { 800, 200, 1600, 0, -400 }, Enumerable.Range(0, 100).Select(ArenaPhysics.Gravity).Distinct());
        Assert.Equal(230, ArenaPhysics.Lift(0, 100, true));
        Assert.Equal(0, ArenaPhysics.Lift(0, 240, true));
        Assert.Equal(0, ArenaPhysics.Lift(1, 100, false));
        Assert.Equal(160, ArenaPhysics.Lift(1, -80, true));
        Assert.Equal(0, ArenaPhysics.Lift(2, 0, true));
        Assert.Equal(10, ArenaPhysics.CrashDamage(401));
        Assert.Equal(20, ArenaPhysics.CrashDamage(1000));
    }
}
