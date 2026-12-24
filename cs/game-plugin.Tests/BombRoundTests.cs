using CaorenCup.Gamemodes.Chaos;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class BombRoundTests
{
    [Fact]
    public void Medical_caps_are_shared_sliding_seconds_not_wall_clock_buckets()
    {
        var damage = new BombRules.Limit(80);
        var healing = new BombRules.Limit(40);
        Assert.Equal(60, damage.Spend(60, .90));
        Assert.Equal(20, damage.Spend(90, 1.04));
        Assert.Equal(0, damage.Spend(10, 1.89));
        Assert.Equal(60, damage.Remaining(1.90));
        Assert.Equal(80, damage.Remaining(2.05));
        Assert.Equal(24, healing.Spend(24, .1));
        Assert.Equal(16, healing.Spend(45, .2));
        Assert.Equal(0, healing.Spend(1, 1.09));
        Assert.Equal(24, healing.Spend(30, 1.10));
    }

    [Fact]
    public void Firework_first_source_survives_finisher_and_chain_has_its_own_timer()
    {
        var marks = new BombRules.Marks();
        Assert.True(marks.TryMark(10, 20, 4, false, out _));
        Assert.True(marks.Protected(10, 4.999));
        Assert.False(marks.Protected(10, 5));
        Assert.False(marks.TryMark(10, 30, 5.1, false, out _));
        Assert.Equal(20u, marks.Get(10)!.Value.Source);
        Assert.Empty(marks.Due(6.999, false));
        Assert.Equal(new uint[] { 10 }, marks.Due(7, false));
        Assert.True(marks.Release(10));
        Assert.False(marks.Release(10));
        Assert.True(marks.TryMark(40, 10, 7, false, out _));
        Assert.Equal(10u, marks.Get(40)!.Value.Source);
        Assert.Empty(marks.Due(9.99, false));
        Assert.Equal(new uint[] { 40 }, marks.Due(10, false));
    }

    [Theory]
    [InlineData(0, 200)]
    [InlineData(125, 100)]
    [InlineData(250, 0)]
    [InlineData(450, 0)]
    public void Blast_damage_falls_off_to_zero(float distance, int expected) =>
        Assert.Equal(expected, BombRules.ExplosionDamage(distance));

    [Fact]
    public void Reapplying_an_existing_mark_does_not_rescue_but_new_mark_does()
    {
        var marks = new BombRules.Marks();
        Assert.True(marks.TryMark(1, 3, 3, true, out var saved));
        Assert.False(saved);
        Assert.True(marks.TryMark(2, 4, 8, true, out _));
        Assert.False(marks.TryMark(2, 1, 9, true, out saved));
        Assert.False(saved);
        Assert.True(marks.TryMark(3, 1, 9.999, true, out saved));
        Assert.True(saved);
        Assert.Null(marks.Get(1));
        Assert.Equal(4u, marks.Get(2)!.Value.Source);
        Assert.Equal(1u, marks.Get(3)!.Value.Source);
        Assert.Equal(new uint[] { 2, 3 }, marks.Due(10, true).Order());
        Assert.True(marks.Release(3));
        Assert.False(marks.Release(3));
    }

    [Fact]
    public void Turret_cannot_redeploy_while_hot_and_movement_breaks_deployment()
    {
        var turret = new BombRules.Turret();
        turret.Update(1, 0, true, false);
        turret.Update(2.49, 1.49, true, false);
        Assert.False(turret.Active);
        turret.Update(2.5, .01, true, false);
        Assert.True(turret.Active);
        turret.Update(5, 2.5, true, true);
        turret.Update(6, 1, true, false);
        Assert.Equal(.5, turret.Heat);
        turret.Update(10.5, 4.5, true, true);
        Assert.False(turret.Active);
        Assert.Equal(13.5, turret.LockedUntil);
        turret.Update(13.49, 2.99, true, false);
        Assert.False(turret.Active);
        turret.Update(13.5, .01, true, false);
        turret.Update(15, 1.5, true, false);
        Assert.True(turret.Active);
        turret.Update(15.01, .01, false, false);
        Assert.False(turret.Active);
    }

    [Fact]
    public void Pulse_and_T_reveal_remain_anchored_to_plant_time()
    {
        Assert.False(BombRules.RadarPulse(0));
        Assert.False(BombRules.RadarPulse(9.999));
        Assert.True(BombRules.RadarPulse(10));
        Assert.True(BombRules.RadarPulse(11.999));
        Assert.False(BombRules.RadarPulse(12));
        Assert.False(BombRules.RevealTerrorists(44.999));
        Assert.True(BombRules.RevealTerrorists(45));
        Assert.True(BombRules.RadarPulse(80));
        Assert.True(BombRules.RevealTerrorists(89));
    }

    [Fact]
    public void Quiz_rejects_duplicate_answers_and_rewards_a_unique_three_question_streak()
    {
        var q = new BombRules.Quiz();
        var rng = new Random(12);
        for (int i = 1; i <= 3; i++)
        {
            q.Ask(i * 20, false, rng);
            Assert.Equal(i * 20 + 6, q.End);
            var choices = q.Question.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            int answer = i switch
            {
                1 => int.Parse(choices[0]) + int.Parse(choices[2]),
                2 => int.Parse(choices[0]) * int.Parse(choices[2]),
                _ => (int.Parse(choices[0].TrimStart('(')) + int.Parse(choices[2].TrimEnd(')'))) *
                    int.Parse(choices[4]) - int.Parse(choices[6])
            };
            var values = new[] { choices[^5], choices[^3], choices[^1] };
            int slot = Array.IndexOf(values, answer.ToString()) + 1;
            Assert.InRange(slot, 1, 3);
            Assert.Equal(BombRules.Quiz.Verdict.Wrong, q.Answer(2, slot % 3 + 1, q.End - 5));
            Assert.Equal(BombRules.Quiz.Verdict.Unavailable, q.Answer(2, slot, q.End - 4));
            Assert.Equal(i == 3 ? BombRules.Quiz.Verdict.Streak : BombRules.Quiz.Verdict.First,
                q.Answer(3, slot, q.End - 3));
            Assert.Equal(BombRules.Quiz.Verdict.Correct, q.Answer(1, slot, q.End - 2));
            Assert.Equal(BombRules.Quiz.Verdict.Unavailable, q.Answer(4, slot, q.End));
        }
        q.Ask(65, true, rng);
        Assert.True(q.Final);
        Assert.Equal(73, q.End);
        Assert.Equal(-10, BombRules.FuseChange(2));
        Assert.Equal(10, BombRules.FuseChange(3));
    }

    [Theory]
    [InlineData(3, false, 24)]
    [InlineData(1, true, 8)]
    [InlineData(0, true, 0)]
    [InlineData(0, false, -4)]
    public void Oxygen_only_heals_real_smoke_and_actual_blast_gaps_are_neutral(int clouds, bool gap, int expected) =>
        Assert.Equal(expected, BombRules.OxygenDelta(clouds, gap));

    [Fact]
    public void Scan_must_stay_on_one_target_and_inspection_aborts_progress()
    {
        var aim = new BombRules.AimScan();
        Assert.False(aim.Update(1, 1));
        Assert.False(aim.Update(2, 1.45));
        Assert.False(aim.Update(2, 1.9));
        Assert.False(aim.Update(0, 1.95));
        Assert.False(aim.Update(2, 2.0));
        Assert.True(aim.Update(2, 2.5));
        Assert.False(aim.Update(1, 10.49));
        Assert.False(aim.Update(1, 10.5));
        Assert.True(aim.Update(1, 11));
    }

    [Theory]
    [InlineData(7.90, 8, 8.5, 125, true)]
    [InlineData(7.90, 8, 8.5, 401, false)]
    [InlineData(7, 8, 8.5, 125, false)]
    [InlineData(8.1, 8, 8.5, 125, false)]
    [InlineData(7.90, 8, 11, 125, false)]
    public void Smoke_gap_requires_recent_density_before_a_nearby_blast(
        double occupied, double burst, double now, float distance, bool safe) =>
        Assert.Equal(safe, BombRules.Blasted(occupied, burst, now, distance));

    [Theory]
    [InlineData(20, "weapon_smokegrenade", false, true)]
    [InlineData(20, "weapon_molotov", false, true)]
    [InlineData(20, "weapon_incgrenade", true, false)]
    [InlineData(21, "weapon_smokegrenade", false, false)]
    [InlineData(34, "weapon_smokegrenade", false, false)]
    [InlineData(34, "weapon_hegrenade", true, true)]
    public void Replacement_depends_on_the_mode_and_previous_throw(int game, string weapon, bool spent, bool grant) =>
        Assert.Equal(grant, BombRules.GrantRefill(game, weapon, spent));

    [Theory]
    [InlineData(3, false, false, 3, true)]
    [InlineData(2.99, false, false, 3, false)]
    [InlineData(4, true, false, 3, false)]
    [InlineData(4, false, true, 3, false)]
    [InlineData(4, false, false, 2, false)]
    public void Revenge_ignores_a_changed_team_existing_life_or_repeated_spawn(
        double now, bool requested, bool alive, byte side, bool expected) =>
        Assert.Equal(expected, BombRules.ReviveDue(now, 3, requested, alive, side, 3));

    [Theory]
    [InlineData(100, 125)]
    [InlineData(175, 200)]
    [InlineData(200, 200)]
    public void Blood_maximum_caps_at_two_hundred(int current, int expected) =>
        Assert.Equal(expected, BombRules.MaxAfterKill(current));
}
