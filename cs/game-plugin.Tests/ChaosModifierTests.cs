using CaorenCup.Gamemodes.Chaos;
using Xunit;
using Vec = System.Numerics.Vector3;

namespace CaorenCup.GamePlugin.Tests;

public sealed class ChaosModifierTests
{
    [Theory]
    [InlineData("weapon_hegrenade", 5)]
    [InlineData("weapon_flashbang", 8)]
    [InlineData("weapon_incgrenade", 12)]
    [InlineData("weapon_molotov", 12)]
    [InlineData("weapon_decoy", 16)]
    [InlineData("weapon_smokegrenade", 22)]
    public void Unlimited_refunds_have_distinct_minimum_delays(string weapon, int seconds) =>
        Assert.Equal(seconds, ModifierRules.ReturnDelay(weapon));

    [Fact]
    public void Air_jumps_do_not_spend_charges_when_already_rising_faster()
    {
        int charges = 0;
        Assert.False(ModifierRules.TryAirJump(ref charges, 200));
        Assert.False(ModifierRules.TryAirJump(ref charges, 350));
        Assert.Equal(0, charges);
        for (int i = 0; i < 3; i++) Assert.True(ModifierRules.TryAirJump(ref charges, 199));
        Assert.False(ModifierRules.TryAirJump(ref charges, -300));
    }

    [Fact]
    public void Pop_shares_two_launches_and_cooldown_across_attackers()
    {
        int used = 0;
        double ready = 0;
        Assert.False(ModifierRules.TryPop(ref used, ref ready, 250, 1, out _));
        Assert.True(ModifierRules.TryPop(ref used, ref ready, 0, 1, out var first));
        Assert.Equal(250, first);
        Assert.False(ModifierRules.TryPop(ref used, ref ready, -20, 1.59, out _));
        Assert.False(ModifierRules.TryPop(ref used, ref ready, 170, 1.6, out _));
        Assert.True(ModifierRules.TryPop(ref used, ref ready, 0, 1.6, out var second));
        Assert.Equal(160, second);
        Assert.False(ModifierRules.TryPop(ref used, ref ready, -30, 3, out _));
    }

    [Fact]
    public void Movement_is_charge_and_velocity_bounded()
    {
        Assert.False(ModifierRules.Charge(-1, 1, 0));
        Assert.False(ModifierRules.Charge(0, .799, 0));
        Assert.False(ModifierRules.Charge(0, 3.99, 4));
        Assert.True(ModifierRules.Charge(0, .8, 0));
        Assert.Equal(320, ModifierRules.Impulse(50, false));
        Assert.Equal(480, ModifierRules.Impulse(100, false));
        Assert.Equal(-280, ModifierRules.Impulse(50, true));
        Assert.Equal(-350, ModifierRules.Impulse(100, true));
        Assert.Equal(440, ModifierRules.BounceSpeed(400));
        Assert.Equal(600, ModifierRules.BounceSpeed(580));
        Assert.Equal(740, ModifierRules.BounceSpeed(740));
    }

    [Fact]
    public void Timed_effects_do_not_drift_across_skipped_ticks()
    {
        Assert.Equal(300, ModifierRules.Gravity(4.99));
        Assert.Equal(1200, ModifierRules.Gravity(5));
        Assert.Equal(300, ModifierRules.Gravity(30));
        Assert.Equal(60, ModifierRules.FireRate(3.99));
        Assert.Equal(180, ModifierRules.FireRate(4));
        Assert.Equal(60, ModifierRules.FireRate(32));
        Assert.Equal(.7f, ModifierRules.Body(0), 3);
        Assert.Equal(1.25f, ModifierRules.Body(3), 3);
        Assert.Equal(.7f, ModifierRules.Body(6), 3);
    }

    [Fact]
    public void Head_only_and_damage_scaling_are_distinct_rules()
    {
        Assert.Equal(0, ModifierRules.ScaleDamage(100, false, true, false, false));
        Assert.Equal(100, ModifierRules.ScaleDamage(100, true, true, false, false));
        Assert.Equal(25, ModifierRules.ScaleDamage(100, false, false, true, false));
        Assert.Equal(200, ModifierRules.ScaleDamage(100, true, false, true, false));
        Assert.Equal(150, ModifierRules.ScaleDamage(100, false, false, false, true));
    }

    [Theory]
    [InlineData(25)]
    [InlineData(30)]
    public void Healing_limits_are_rolling_and_only_count_hp_actually_restored(int cap)
    {
        var window = new HealingWindow(cap);
        Assert.Equal(0, window.Restore(0, 100, 0));
        Assert.Equal(5, window.Restore(.1, 20, 5));
        Assert.Equal(cap - 5, window.Restore(.5, 50, 50));
        Assert.Equal(0, window.Restore(1, 5, 100));
        Assert.Equal(5, window.Restore(1.1, 50, 100));
        Assert.Equal(cap - 5, window.Restore(1.5, 50, 100));
    }

    [Fact]
    public void Shield_caps_real_loss_and_never_extends_its_window_on_failure()
    {
        var shield = new ShieldWindow();
        Assert.Equal(65, shield.Limit(1, 300));
        shield.Commit(32);
        Assert.Equal(33, shield.Limit(1.2, 80));
        shield.Commit(33);
        Assert.Equal(0, shield.Limit(1.999, 100));
        Assert.Equal(65, shield.Limit(2, 100));
        Assert.Equal(0, shield.Taken);
    }

    [Fact]
    public void Overheal_distinguishes_real_and_temporary_health()
    {
        Assert.Equal((150, 50), ModifierRules.Overheal(100, 100));
        Assert.Equal((110, 10), ModifierRules.Overheal(10, 100));
        Assert.Equal((130, 0), ModifierRules.Overheal(30, 150));
        Assert.Equal(21, ModifierRules.Percent(101, 20));
        Assert.Equal(26, ModifierRules.Percent(101, 25));
    }

    [Fact]
    public void Non_solid_decoys_only_break_for_shots_that_reach_the_body()
    {
        Vec start = new(-128, 0, 56);
        Assert.True(ModifierRules.CrossesDummy(start, new(20, 0, 40), Vec.Zero));
        Assert.False(ModifierRules.CrossesDummy(start, new(-50, 0, 40), Vec.Zero));
        Assert.False(ModifierRules.CrossesDummy(start, new(50, 0, 40), new(0, 32, 0)));
        Assert.False(ModifierRules.CrossesDummy(start, start, Vec.Zero));
    }
}
