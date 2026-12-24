using CaorenCup.Gamemodes.Random;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class RandomMobilityTests
{
    [Fact]
    public void Dash_charges_recover_in_series_and_keep_fractional_progress()
    {
        var dash = new DashBattery();
        Assert.Equal((2, 0f, 0f), dash.Status(10));
        Assert.True(dash.Spend(10));
        Assert.False(dash.Spend(10.24f));
        Assert.True(dash.Spend(10.25f));
        Assert.Equal((0, 13f, 13f), dash.Status(11));
        Assert.False(dash.Spend(12.99f));
        Assert.Equal((1, 16f, 0f), dash.Status(13));
        Assert.True(dash.Spend(15));
        Assert.Equal((1, 19f, 0f), dash.Status(16));
        Assert.Equal((2, 0f, 0f), dash.Status(19));
    }

    [Fact]
    public void Rocket_compensates_gravity_and_only_refuels_on_landing()
    {
        var fuel = new RocketFuel();
        const float dt = 1f / 64;
        float vertical = 0;
        for (int tick = 1; tick <= 96; tick++)
        {
            vertical = fuel.Step(true, false, dt, vertical, 800) - dt * 800;
            Assert.Equal(Math.Min(300, tick * dt * 600), vertical, 3);
        }
        Assert.Equal(0, fuel.Remaining);
        Assert.Equal(-200, fuel.Step(true, false, dt, -200, 800));
        Assert.Equal(-200, fuel.Step(false, false, 1, -200, 800));
        Assert.Equal(0, fuel.Remaining);
        fuel.Step(false, true, .4f, 0, 800);
        Assert.Equal(.6f, fuel.Remaining, 4);
        fuel.Step(false, true, .6f, 0, 800);
        Assert.Equal(1.5f, fuel.Remaining, 4);
        Assert.Equal(-140, fuel.Step(true, false, .1f, -200, 800) - 80);
    }

    [Theory]
    [InlineData(1, 10, 10)]
    [InlineData(2, 10, 15)]
    [InlineData(3, 10, 20)]
    [InlineData(1, 999, 80)]
    [InlineData(2, 999, 120)]
    [InlineData(3, 999, 180)]
    public void Landing_uses_original_damage_and_per_level_cap(int level, float fall, int expected)
    {
        var hit = MotionRules.Landing(level, fall);
        Assert.Equal(expected, hit.Damage);
        Assert.Equal(39.3701f * (level + 2), hit.Radius, 3);
        Assert.Equal(0, MotionRules.Landing(level, 9.999f).Damage);
        Assert.Equal(0, MotionRules.Landing(0, fall).Damage);
    }

    [Theory]
    [InlineData(100, 30)]
    [InlineData(300, 36)]
    [InlineData(500, 60)]
    [InlineData(1000, 90)]
    public void Ram_damage_is_scaled_and_clamped(float speed, int expected) =>
        Assert.Equal(expected, MotionRules.RamDamage(speed));

    [Theory]
    [InlineData(1, 35)]
    [InlineData(2, 25)]
    [InlineData(3, 20)]
    public void Wall_cooldown_and_shared_radar_frequency_are_level_specific(int level, int seconds)
    {
        Assert.Equal(seconds, RandomReferenceRules.ActiveUse(ReferenceBuffs.EarthWall, level).Cooldown);
        Assert.Equal(1, RandomReferenceRules.ActiveUse(ReferenceBuffs.Insight, level).Limit);
        var scan = CaorenCupRandomPlugin.Scan.Begin(3, level, 10);
        for (int step = 0; step <= level; step++)
        {
            Assert.NotNull(scan);
            Assert.Equal(3, scan.Team);
            Assert.Equal(11 + step * 2, scan.Next);
            Assert.Equal((level + 1) * .5f, scan.Lifetime);
            scan = scan.Advance();
        }
        Assert.Null(scan);
    }

    [Fact]
    public void Overdrive_only_extends_during_burst_and_not_beyond_fourteen_seconds()
    {
        var boost = OverdriveWindow.Start(20);
        Assert.Equal(28, boost.Until);
        Assert.Equal(boost, boost.Extend(28));
        for (int i = 0; i < 6; i++) boost = boost.Extend(21 + i);
        Assert.Equal(34, boost.Until);
        Assert.Equal(41, boost.PenaltyUntil);
    }

    [Fact]
    public void Bounty_pays_once_even_if_direct_kill_ends_two_contracts()
    {
        var round = new BountyRound();
        round.Begin(["victim", "killer", "another", "other"], 10);
        Assert.True(round.Finish("victim", "killer", 11));
        Assert.False(round.Finish("killer", "killer", 11));
        Assert.False(round.Finish("victim", "another", 12));
        Assert.False(round.Finish("another", null, 12));
        Assert.True(round.Won("killer"));
        Assert.Empty(round.Expire(39.99f));
        Assert.Equal(new[] { "other" }, round.Expire(40));
        Assert.False(round.Finish("other", "third", 40));
        round.Clear();
        Assert.False(round.Won("killer"));
        Assert.False(round.Any);
    }

    [Theory]
    [InlineData(true, false, true, 1200, false)]
    [InlineData(true, false, true, 1200.1f, true)]
    [InlineData(true, false, false, 1250, true)]
    [InlineData(false, true, true, 10, true)]
    [InlineData(false, true, false, 1500, false)]
    [InlineData(false, false, true, 1500, false)]
    public void Only_distance_bounty_or_enemy_weakness_overrides_cloak(
        bool bounty, bool weak, bool enemy, float distance, bool expected) =>
        Assert.Equal(expected, RandomSecondBatchRules.Exposed(bounty, weak, enemy, distance));
}
