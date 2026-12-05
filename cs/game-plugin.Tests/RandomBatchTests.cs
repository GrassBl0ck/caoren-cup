using CaorenCup.Contracts;
using CaorenCup.Gamemodes.Random;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class RandomBatchTests
{
    [Fact]
    public void Expanded_inventory_overrides_stock_caps_without_overriding_other_native_refusals()
    {
        var allowed = CounterStrikeSharp.API.Modules.Utils.AcquireResult.Allowed;
        var type = CounterStrikeSharp.API.Modules.Utils.AcquireResult.ReachedGrenadeTypeLimit;
        var total = CounterStrikeSharp.API.Modules.Utils.AcquireResult.ReachedGrenadeTotalLimit;
        var restriction = (CounterStrikeSharp.API.Modules.Utils.AcquireResult)99;
        var expanded = RandomGrenadeCapacity.Get("weapon_hegrenade", 1, 1);
        Assert.Equal(allowed, RandomGrenadeCapacity.ResolveAcquisition(type, (4, 1), expanded));
        Assert.Equal(type, RandomGrenadeCapacity.ResolveAcquisition(allowed, (4, 3), expanded));
        Assert.Equal(total, RandomGrenadeCapacity.ResolveAcquisition(allowed, (8, 1), expanded));
        Assert.Equal(restriction, RandomGrenadeCapacity.ResolveAcquisition(restriction, (1, 1), expanded));
    }

    [Fact]
    public void Native_ceiling_and_client_display_do_not_give_expansion_to_other_players_or_types()
    {
        Assert.Equal((4, 2, 1), RandomGrenadeCapacity.ClientLimits(0, 0));
        Assert.Equal((4, 2, 3), RandomGrenadeCapacity.ClientLimits(0, 2));
        var allowed = CounterStrikeSharp.API.Modules.Utils.AcquireResult.Allowed;
        var type = CounterStrikeSharp.API.Modules.Utils.AcquireResult.ReachedGrenadeTypeLimit;
        Assert.Equal(allowed, RandomGrenadeCapacity.ResolveAcquisition(allowed, (2, 2),
            RandomGrenadeCapacity.Get("weapon_hegrenade", 0, 2)));
        Assert.Equal(type, RandomGrenadeCapacity.ResolveAcquisition(allowed, (2, 1),
            RandomGrenadeCapacity.Get("weapon_smokegrenade", 0, 2)));
        Assert.Equal(type, RandomGrenadeCapacity.ResolveAcquisition(allowed, (2, 1),
            RandomGrenadeCapacity.Get("weapon_hegrenade", 0, 0)));
    }

    [Fact]
    public void Grenade_root_uses_real_health_loss_not_post_armor_estimates_or_suppressed_hits()
    {
        const string he = "hegrenade_projectile";
        var postWithoutResult = RandomBatchCombatRules.ResolveHealthLoss(0, 0, 100, 55, false);
        Assert.True(RandomBatchCombatRules.CanRoot(he, false, postWithoutResult));
        Assert.False(RandomBatchCombatRules.CanRoot(he, true, postWithoutResult));
        Assert.False(RandomBatchCombatRules.CanRoot(he, false, RandomBatchCombatRules.ResolveHealthLoss(40, 100, 100, 60, false)));
        Assert.False(RandomBatchCombatRules.CanRoot(he, false, RandomBatchCombatRules.ResolveHealthLoss(75, 100, 100, 25, true)));
        Assert.Equal(20, RandomBatchCombatRules.ResolveHealthLoss(75, 20, 20, 0, false));
    }

    [Fact]
    public void Missing_native_result_still_consumes_a_lethal_one_hp_save_but_not_an_ordinary_hit()
    {
        Assert.True(RandomBatchCombatRules.ConfirmDeathSave(100, 1, 100, false));
        Assert.True(RandomBatchCombatRules.ConfirmDeathSave(1, 1, 5, false));
        Assert.False(RandomBatchCombatRules.ConfirmDeathSave(100, 1, 99, false));
        Assert.False(RandomBatchCombatRules.ConfirmDeathSave(100, 1, 500, true));
        Assert.False(RandomBatchCombatRules.ConfirmDeathSave(0, 1, 500, false));
    }
    private static RandomMatch Match(BuffDefinition[] cards, int firstRound = 1)
    {
        var match = new RandomMatch(cards, _ => { }, () => 0, roundCoupons: 18);
        match.Start();
        match.ObservePlayer(new("p", "持卡者", 2));
        match.ObservePlayer(new("q", "对手", 3));
        Assert.True(match.BeginRound(firstRound, ["p", "q"]));
        return match;
    }

    private static BuffDefinition Catalog(string key) => RandomCatalog.Find(key)! with { Quality = "D" };
    private static BuffDefinition Card(string key, int max = 1, int cost = 3) =>
        new(key, key, key, "补给", "简述", "详述", max, cost);

    [Fact]
    public void Capacity_keeps_defaults_and_saturates_individual_and_total_limits_independently()
    {
        Assert.Equal((4, 2), RandomGrenadeCapacity.Get("weapon_flashbang", 0, 0));
        Assert.Equal((4, 1), RandomGrenadeCapacity.Get("weapon_smokegrenade", 0, 0));
        Assert.Equal((4, 3), RandomGrenadeCapacity.Get("weapon_hegrenade", 0, 2));
        Assert.Equal((8, 4), RandomGrenadeCapacity.Get("weapon_flashbang", 1, 0));
        Assert.Equal((20, 5), RandomGrenadeCapacity.Get("weapon_smokegrenade", 4, 2));
        Assert.Equal((20, 10), RandomGrenadeCapacity.Get("weapon_smokegrenade", 9, 0));
        Assert.Equal((20, 10), RandomGrenadeCapacity.Get("weapon_hegrenade", 99, 2));
    }

    [Fact]
    public void Reserve_stops_drafting_only_after_every_capacity_stops_growing()
    {
        var reserve = Catalog(RandomCatalog.GrenadeReserve);
        var match = Match([reserve]);
        Assert.True(match.DebugChange(new("give", "p", reserve.Key, 8)).Success);
        var opened = match.View("p", true)!;
        Assert.Equal(9, Assert.Single(opened.Offers).Level);
        Assert.True(match.Purchase("p", reserve.Key, opened.Revision, true).Success);
        Assert.True(match.EndRound(1));
        Assert.True(match.BeginRound(2, ["p"]));
        Assert.Empty(match.View("p", true)!.Offers);
    }

    [Fact]
    public void Copy_discount_is_guaranteed_with_a_lock_and_survives_reroll()
    {
        var copy = Catalog(RandomCatalog.Copycat);
        var priced = Card("prize", 5, 9);
        var match = Match([Card("locked", 3), Card("other"), Card("extra"), Card("unused"), copy, priced]);
        Assert.True(match.DebugChange(new("give", "p", copy.Key, 1)).Success);
        Assert.True(match.DebugChange(new("give", "q", priced.Key, 3)).Success);
        Assert.True(match.SetLock("p", "locked", match.View("p", true)!.Revision, true).Success);
        var record = match.TryCopyFromKill("p", "q")!;
        Assert.Equal(1, record.Level);
        Assert.Equal(4, record.Cost);
        Assert.Null(match.TryCopyFromKill("p", "q"));
        Assert.True(match.EndRound(1));
        Assert.True(match.BeginRound(2, ["p","q"]));
        var before = match.View("p", true)!;
        Assert.Equal(4, before.Offers.Single(card => card.Key == priced.Key).Cost);
        Assert.True(match.Reroll("p", before.Revision, true).Success);
        before = match.View("p", true)!;
        Assert.Contains(before.Offers, card => card.Key == "locked");
        Assert.Equal(4, before.Offers.Single(card => card.Key == priced.Key).Cost);
        Assert.True(match.Purchase("p", priced.Key, before.Revision, true).Success);
        var after = match.View("p", true)!;
        Assert.Equal(before.Coupons - 4, after.Coupons);
        Assert.Equal(1, match.Level("p", priced.Key));
        Assert.Equal(9, after.Owned.Single(card => card.Key == priced.Key).Cost);
    }

    [Fact]
    public void Copy_limit_counts_purchases_not_ignored_offers()
    {
        var copy = Catalog(RandomCatalog.Copycat);
        var prize = Card("prize", 8, 7);
        var match = Match([copy, prize, Card("other")]);
        Assert.True(match.DebugChange(new("give", "p", copy.Key, 1)).Success);
        Assert.True(match.DebugChange(new("give", "q", prize.Key, 8)).Success);
        for (var round = 1; round <= 5; round++)
        {
            Assert.NotNull(match.TryCopyFromKill("p", "q"));
            Assert.True(match.EndRound(round));
            Assert.True(match.BeginRound(round + 1, ["p", "q"]));
            if (round <= 2) continue;
            var view = match.View("p", true)!;
            Assert.Equal(3, view.Offers.Single(card => card.Key == prize.Key).Cost);
            Assert.True(match.Purchase("p", prize.Key, view.Revision, true).Success);
        }
        Assert.Null(match.TryCopyFromKill("p", "q"));
        Assert.Equal(3, match.Level("p", prize.Key));
    }

    [Theory]
    [InlineData(2, -0.50f)]
    [InlineData(3, 0.75f)]
    public void Wager_is_for_the_whole_next_round_and_is_removed_at_its_end(int winner, float multiplier)
    {
        var wager = Catalog(RandomCatalog.Wager);
        var match = Match([wager], firstRound: 12);
        Assert.True(match.DebugChange(new("give", "p", wager.Key, 1)).Success);
        Assert.Equal(0, match.WagerDamageAdjustment("p"));
        Assert.True(match.EndRound(12, winner));
        match.ObservePlayer(new("p", "持卡者", 3));
        Assert.True(match.BeginRound(13, ["p"]));
        Assert.Equal(multiplier, match.WagerDamageAdjustment("p"));
        Assert.Equal(multiplier, match.WagerDamageAdjustment("p"));
        Assert.True(match.EndRound(13, 3));
        Assert.True(match.BeginRound(14, ["p"]));
        Assert.Equal(0, match.Level("p", wager.Key));
        Assert.Equal(0, match.WagerDamageAdjustment("p"));
        Assert.Contains(match.View("p", true)!.Offers, card => card.Key == wager.Key);
    }

    [Fact]
    public void Flat_and_current_value_effects_compose_without_breaking_hard_caps()
    {
        Assert.Equal(190, RandomAttributes.MaxHealth(100, false, 0, hardyLevel: 6));
        Assert.Equal(52, RandomAttributes.MaxHealth(100, false, 0, hardyLevel: 2, ant: true));
        Assert.Equal(290, RandomAttributes.MaxHealth(100, true, 5, hardyLevel: 6));
        Assert.Equal(.25f, RandomAttributes.BodyScale(1, -.2f, ant: true), 3);
        Assert.Equal(350, RandomAttributes.Speed(200, false, false, 0, 0, false, 0, false, false, false, ant: true, sniper: true), 3);
        Assert.Equal(380, RandomAttributes.GunDamage(100, 0, false, 0, 3f - .2f), 3);
    }

    [Theory]
    [InlineData("hegrenade_projectile", false, 41, true)]
    [InlineData("hegrenade_projectile", false, 40, false)]
    [InlineData("hegrenade_projectile", true, 80, false)]
    [InlineData("inferno", false, 80, false)]
    public void Root_requires_manual_he_and_more_than_forty_actual_health_damage(
        string weapon, bool generated, int lost, bool expected) =>
        Assert.Equal(expected, RandomBatchCombatRules.CanRoot(weapon, generated, lost));
}
