using CaorenCup.Contracts;
using CaorenCup.Gamemodes.Random;
using CounterStrikeSharp.API.Modules.Utils;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class RandomBatchTests
{
    [Theory]
    [InlineData(2, 3, false, false, RandomDamageSourceKind.Enemy, true, true)]
    [InlineData(3, 3, false, false, RandomDamageSourceKind.Teammate, false, false)]
    [InlineData(3, 3, true, false, RandomDamageSourceKind.Self, false, false)]
    [InlineData(3, 3, true, true, RandomDamageSourceKind.Environment, false, true)]
    [InlineData(2, 3, false, true, RandomDamageSourceKind.Environment, false, true)]
    [InlineData(null, 3, false, false, RandomDamageSourceKind.Environment, false, true)]
    public void Default_damage_effects_distinguish_enemy_environment_team_and_self(int? attackerTeam, int victimTeam,
        bool samePlayer, bool environmentalCause, RandomDamageSourceKind expected, bool outgoing, bool incoming)
    {
        var source = RandomBatchCombatRules.ClassifyDamageSource(attackerTeam, victimTeam, samePlayer, environmentalCause);
        Assert.Equal(expected, source);
        Assert.Equal(outgoing, RandomBatchCombatRules.CountsAsOutgoing(source));
        Assert.Equal(incoming, RandomBatchCombatRules.CountsAsIncoming(source));
    }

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

    [Theory]
    [InlineData(AcquireMethod.Buy)]
    [InlineData(AcquireMethod.BuyWithCtrl)]
    public void Third_he_purchase_uses_both_cards_and_current_inventory(AcquireMethod method)
    {
        var match = Match([Catalog(RandomCatalog.GrenadeReserve), Catalog(RandomCatalog.Nuke)]);
        Assert.True(match.DebugChange(new("give", "p", RandomCatalog.GrenadeReserve, 1)).Success);
        Assert.True(match.DebugChange(new("give", "p", RandomCatalog.Nuke, 1)).Success);
        var reserve = match.Level("p", RandomCatalog.GrenadeReserve);
        var nuke = match.Level("p", RandomCatalog.Nuke);
        var limits = RandomGrenadeCapacity.Get("weapon_hegrenade", reserve, nuke);
        Assert.Equal((8, 3), limits);
        Assert.Equal(3, RandomGrenadeCapacity.ClientLimits(reserve, nuke).Other);
        Assert.Equal(AcquireResult.Allowed, RandomGrenadeCapacity.ResolveAcquisition(
            AcquireResult.AlreadyPurchased, (2, 2), limits, method));
        Assert.Equal(AcquireResult.ReachedGrenadeTypeLimit, RandomGrenadeCapacity.ResolveAcquisition(
            AcquireResult.Allowed, (3, 3), limits, method));
        Assert.Equal(AcquireResult.NotAllowedByProhibition, RandomGrenadeCapacity.ResolveAcquisition(
            AcquireResult.NotAllowedByProhibition, (2, 2), limits, method));
        Assert.Equal(AcquireResult.AlreadyPurchased, RandomGrenadeCapacity.ResolveAcquisition(
            AcquireResult.AlreadyPurchased, (2, 2), limits));
    }

    [Theory]
    [InlineData("weapon_hegrenade", 1, 0, 2)]
    [InlineData("weapon_hegrenade", 1, 1, 3)]
    [InlineData("weapon_hegrenade", 1, 2, 4)]
    [InlineData("weapon_smokegrenade", 1, 2, 2)]
    [InlineData("weapon_flashbang", 1, 2, 4)]
    [InlineData("weapon_molotov", 0, 0, 1)]
    [InlineData("weapon_incgrenade", 0, 0, 1)]
    [InlineData("weapon_hegrenade", 9, 2, 10)]
    public void Only_direct_rewards_can_exceed_the_purchase_quota(string weapon, int reserve, int nuke, int cap)
    {
        var purchase = RandomGrenadeCapacity.Get(weapon, reserve, nuke);
        var reward = RandomGrenadeCapacity.ForReward(weapon, purchase);
        Assert.Equal(cap, purchase.PerType);
        Assert.Equal(cap + 3, reward.PerType);
        for (var amount = cap; amount <= cap + 3; ++amount)
        {
            foreach (var method in new[] { AcquireMethod.Buy, AcquireMethod.BuyWithCtrl, AcquireMethod.PickUp })
                Assert.NotEqual(AcquireResult.Allowed, RandomGrenadeCapacity.ResolveAcquisition(
                    AcquireResult.Allowed, (amount, amount), purchase, method));
            Assert.Equal(amount < cap + 3 ? AcquireResult.Allowed : AcquireResult.ReachedGrenadeTypeLimit,
                RandomGrenadeCapacity.ResolveAcquisition(AcquireResult.ReachedGrenadeTotalLimit,
                    (purchase.Total + amount, amount), reward));
        }
    }

    [Fact]
    public void Reward_quota_follows_the_current_cards_without_granting_purchase_space()
    {
        const string he = "weapon_hegrenade";
        var afterSale = RandomGrenadeCapacity.Get(he, 1, 0);
        Assert.Equal(AcquireResult.ReachedGrenadeTypeLimit, RandomGrenadeCapacity.ResolveAcquisition(
            AcquireResult.Allowed, (6, 6), RandomGrenadeCapacity.ForReward(he, afterSale)));
        Assert.Equal(AcquireResult.ReachedGrenadeTypeLimit, RandomGrenadeCapacity.ResolveAcquisition(
            AcquireResult.Allowed, (2, 2), afterSale));
        var decoy = RandomGrenadeCapacity.Get("weapon_decoy", 1, 0);
        Assert.Equal(decoy, RandomGrenadeCapacity.ForReward("weapon_decoy", decoy));
    }

    [Theory]
    [InlineData("hegrenade_projectile", "weapon_hegrenade")]
    [InlineData("flashbang_projectile", "weapon_flashbang")]
    [InlineData("smokegrenade_projectile", "weapon_smokegrenade")]
    [InlineData("decoy_projectile", "weapon_decoy")]
    [InlineData("molotov_projectile", "weapon_molotov")]
    [InlineData("incgrenade_projectile", "weapon_incgrenade")]
    [InlineData("inferno", null)]
    public void Split_uses_the_actual_projectile_kind(string designer, string? weapon) =>
        Assert.Equal(weapon, CaorenCupRandomPlugin.ReferenceSplitWeapon(designer));

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 3)]
    [InlineData(3, 5)]
    public void Each_split_level_counts_the_original_and_explains_the_he_effect(int level, int total)
    {
        Assert.Equal(total, 1 + RandomReferenceRules.ForkCount(level));
        var copy = RandomCatalog.Find(ReferenceBuffs.GrenadeSplit)!.View(level).DetailedDescription;
        Assert.Contains("高爆手雷", copy);
        Assert.Contains($"共{total}颗", copy);
        Assert.Contains("每回合共5次", copy);
    }

    [Fact]
    public void Full_strength_forks_get_he_buffs_but_cluster_submunitions_do_not()
    {
        const string he = "hegrenade_projectile";
        Assert.True(RandomBatchCombatRules.ReceivesHeBuffs(he, false, null));
        Assert.True(RandomBatchCombatRules.ReceivesHeBuffs(he, true, ReferenceBuffs.GrenadeSplit));
        Assert.True(RandomBatchCombatRules.CanRoot(he, true, 41, ReferenceBuffs.GrenadeSplit));
        Assert.False(RandomBatchCombatRules.ReceivesHeBuffs(he, true, "cluster_he"));
        Assert.False(RandomBatchCombatRules.ReceivesHeBuffs("flashbang_projectile", true, ReferenceBuffs.GrenadeSplit));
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
