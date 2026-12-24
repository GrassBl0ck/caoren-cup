using CaorenCup.Gamemodes.Random;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class RandomCombatStateTests
{
    [Fact]
    public void Recovery_is_measured_against_actual_hp_and_independent_caps()
    {
        Assert.Equal(0, CombatAmounts.Drain(0, 0, 100));
        Assert.Equal(24, CombatAmounts.Drain(50, 0, 24));
        Assert.Equal(10, CombatAmounts.Drain(500, 190, 500));
        Assert.Equal(0, CombatAmounts.Drain(20, 200, 10));
        Assert.Equal(5, CombatAmounts.Pistol(100));
        Assert.Equal(15, CombatAmounts.Pistol(32768));
        Assert.Equal(20, CombatAmounts.Overheal(150, 50, 180, 100, false));
        Assert.Equal(0, CombatAmounts.Overheal(150, 50, 0, 500, false));
        Assert.Equal(100, CombatAmounts.Overheal(150, 50, 0, 32768, true));
        Assert.True(CombatAmounts.UpdateBleed(1, 3));
        Assert.True(CombatAmounts.UpdateBleed(3, 3));
        Assert.False(CombatAmounts.UpdateBleed(3, 2));
    }

    [Fact]
    public void Rewind_and_emergency_thresholds_scale_with_current_maximum()
    {
        Assert.False(CombatAmounts.Rewind(20, 101));
        Assert.True(CombatAmounts.Rewind(21, 101));
        Assert.False(CombatAmounts.Rewind(24, 1500));
        Assert.True(CombatAmounts.Rewind(25, 1500));
        Assert.Equal(0, CombatAmounts.Emergency(0, 1500));
        Assert.Equal(0, CombatAmounts.Emergency(26, 101));
        Assert.Equal(26, CombatAmounts.Emergency(25, 101));
        Assert.Equal(8192, CombatAmounts.Emergency(1, 32768));
    }

    [Theory]
    [InlineData(1, 50, 6, 15)]
    [InlineData(2, 100, 5, 25)]
    [InlineData(3, 150, 4, 50)]
    public void Mitigation_precedes_absorption_and_every_hit_delays_recharge(int level, int cap, int delay, int rate)
    {
        var shield = new ChargeShield(level);
        var mitigated = RandomAttributes.GunDamage(100, 0, false, .75f);
        Assert.Equal(0, shield.Absorb(mitigated, 0));
        Assert.Equal(cap - 25, shield.Remaining);
        Assert.Equal(15, shield.Absorb(cap - 10, 1));
        Assert.Equal(0, shield.Remaining);
        shield.Tick(1 + delay);
        Assert.Equal(0, shield.Remaining);
        shield.Tick(2 + delay);
        Assert.Equal(rate, shield.Remaining);
        Assert.Equal(0, shield.Absorb(rate, 3 + delay));
        shield.Tick(4 + delay);
        Assert.Equal(0, shield.Remaining);
        shield.Tick(100);
        Assert.Equal(cap, shield.Remaining);
    }

    [Fact]
    public void Extra_health_participates_in_subsequent_halvings_without_being_reapplied()
    {
        var state = new CaorenCupRandomPlugin.RoundHealth(RandomCatalog.HalfLife, 32768, 0, 5);
        Assert.Equal(32768, state.Advance(100, 0, 0));
        Assert.Equal(16384, state.Advance(32768, 0, 5));
        Assert.Equal(15534, state.Advance(15384, 150, 8));
        Assert.Equal(7767, state.Advance(15534, 150, 10));
        Assert.Equal(8267, state.Maximum);
        Assert.Equal(3884, state.Advance(7767, 150, 15));
        Assert.Equal(4134, state.Maximum);
        Assert.Equal(3884, state.Advance(3884, 150, 16));
    }

    [Fact]
    public void Legacy_gives_at_most_four_stacks_and_each_teammate_contributes_once()
    {
        var bonus = new LegacyBonus();
        var match = new RandomMatch();
        match.Start();
        foreach (var id in new[] { "ally", "victim" }) match.ObservePlayer(new(id, id, 2));
        match.BeginRound(1, ["ally", "victim"]);
        Assert.True(match.DebugChange(new("give", "ally", RandomCatalog.TeamRescue)).Success);
        Assert.True(match.TryReserve("victim", RandomCatalog.TeamRescue, 1, 0, 1, out var ticket, channel: "victim"));
        Assert.True(match.Complete(ticket, () => true, 1));
        match.ObservePlayer(new("victim", "重连", 2));
        Assert.False(match.TryReserve("victim", RandomCatalog.TeamRescue, 1, 0, 2, out _, channel: "victim"));
        Assert.True(match.TryReserve("ally", RandomCatalog.TeamRescue, 1, 0, 3, out _, channel: "ally"));
        for (var i = 0; i < 6; i++) bonus = bonus.Add(2);
        Assert.Equal(4, bonus.Stacks);
        Assert.Equal(160, bonus.Health);
        Assert.Equal(100, bonus.Speed);
        Assert.Equal(.6f, bonus.Damage, 4);
        Assert.Equal(410, RandomAttributes.MaxHealth(100, false, 0, partners: true, extraHealth: bonus.Health));
    }

    [Fact]
    public void Knockups_share_a_sliding_window_and_speed_modifiers_use_the_upgraded_base()
    {
        var window = new KnockupWindow();
        window.Record(2);
        window.Record(3);
        Assert.False(window.Available(3.99f));
        Assert.True(window.Available(4));
        window.Record(4);
        Assert.False(window.Available(4.99f));
        Assert.True(window.Available(5));

        Assert.Equal(750, RandomAttributes.Speed(250, false, false, 0, 0, false, 0, false, true, false, diagonalLevel: 3));
        Assert.Equal(725, RandomAttributes.Speed(250, false, false, 0, 0, false, 2, true, false, false,
            sniper: true, partners: true, sniperLevel: 3, extraSpeed: 50));
        Assert.Equal(100 * 1.03f * 1.03f * 3.1f, RandomAttributes.GunDamage(
            RandomAttributes.UpgradedDamage(100, 2), 0, false, 0, 3f + RandomReferenceRules.LegMultiplier(3, 1)), 3);
    }
}
