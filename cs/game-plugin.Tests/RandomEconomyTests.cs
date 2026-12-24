using CaorenCup.Contracts;
using CaorenCup.Gamemodes.Random;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class RandomEconomyTests
{
    private static RandomMatch Start(IReadOnlyList<BuffDefinition>? cards = null, params string[] players)
    {
        var match = new RandomMatch(cards, shuffle: _ => { }, roll: () => 0);
        match.Start();
        foreach (var id in players) match.ObservePlayer(new(id, id, 2));
        match.BeginRound(1, players);
        return match;
    }

    private static BuffDefinition[] Pool(int count = 7) => Enumerable.Range(0, count)
        .Select(index => new BuffDefinition("card" + index, "D-" + index, "卡" + index, "战术", "简", "详", 2)).ToArray();

    [Fact]
    public void Refunding_first_purchase_refills_its_slot_and_leaves_one_different_purchase()
    {
        var pool = Pool();
        pool[1] = pool[1] with { Cost = -3 };
        pool[2] = pool[2] with { Cost = 7 };
        var match = Start(pool, "p");
        var first = match.View("p", true)!;
        Assert.True(match.Purchase("p", "card1", first.Revision, true).Success);

        var next = match.View("p", true)!;
        Assert.Equal(7, next.Coupons);
        Assert.Equal(new[] { "card0", "card3", "card2" }, next.Offers.Select(card => card.Key));
        Assert.False(match.AllDraftsComplete(["p"]));
        Assert.False(match.Purchase("p", "card1", next.Revision, true).Success);
        Assert.True(match.Purchase("p", "card2", next.Revision, true).Success);

        var completed = match.View("p", true)!;
        Assert.Equal(0, completed.Coupons);
        Assert.Equal(new[] { "card0", "card3", "card4" }, completed.Offers.Select(card => card.Key));
        Assert.True(match.AllDraftsComplete(["p"]));
        Assert.False(match.Purchase("p", "card0", completed.Revision, true).Success);
        Assert.False(match.Reroll("p", completed.Revision, true).Success);
        match.EndRound(1);
        match.BeginRound(2, ["p"]);
        Assert.Contains(match.View("p", true)!.Offers, card => card.Key == "card1" && card.Level == 2);
    }

    [Fact]
    public void A_player_with_zero_coupons_can_use_the_free_reroll_but_cannot_retry_until_next_round()
    {
        var match = new RandomMatch(Pool(), roll: () => 0, roundCoupons: 0);
        match.Start();
        match.BeginRound(1, ["p"]);
        var view = match.View("p", true)!;
        Assert.Equal(0, view.RerollCost);
        Assert.True(match.Reroll("p", view.Revision, true).Success);

        view = match.View("p", true)!;
        Assert.Equal(0, view.Coupons);
        Assert.Equal(1, view.RerollCost);
        Assert.False(match.Reroll("p", view.Revision, true).Success);
        Assert.Equal(view.Revision, match.View("p", true)!.Revision);
    }

    [Fact]
    public void Approved_preview_cards_use_their_new_primary_category()
    {
        var smoke = RandomCatalog.Find("烟雾列车")!.View(1);
        Assert.Equal("控场", smoke.CategoryLabel);
        Assert.Null(smoke.SecondaryCategory);
        Assert.Equal("个人", smoke.Scope);

        var pearl = RandomCatalog.Find("末影珍珠")!.View(1);
        Assert.Equal("魔法/机动", pearl.CategoryLabel);
        Assert.Equal("魔法", pearl.Category);
        Assert.Equal("机动", pearl.SecondaryCategory);
        Assert.Equal("个人", pearl.Scope);

        var team = RandomCatalog.Find("继承遗志")!.View(2);
        Assert.Equal("防御/资源", team.CategoryLabel);
        Assert.Equal("团队", team.Scope);
        Assert.Equal("远攻/资源", RandomCatalog.Find("核弹")!.View(1).CategoryLabel);
    }

    [Fact]
    public void Approved_catalog_has_all_cards_and_levels_with_fixed_prices()
    {
        Assert.Equal(71, RandomCatalog.Cards.Count);
        Assert.Equal(141, RandomCatalog.Cards.Sum(card => card.MaxLevel));
        foreach (var id in new[] { "C-8", "D-5", "D-6", "S-8", "S-20", "A-30", "D-1", "D-2" })
            Assert.Null(RandomCatalog.Find(id));
        Assert.Equal(71, RandomCatalog.Cards.Select(card => card.Key).Distinct().Count());
        Assert.Equal(71, RandomCatalog.Cards.Select(card => card.DisplayId).Distinct().Count());
        Assert.Equal(18, RandomCatalog.Cards.Count(card => card.Quality == "B"));
        Assert.Equal(29, RandomCatalog.Cards.Count(card => card.Quality == "A"));
        Assert.Equal(24, RandomCatalog.Cards.Count(card => card.Quality == "S"));
        Assert.Equal("高空坠物", RandomCatalog.Find("C-9")!.Name);
        Assert.Equal(3, RandomCatalog.Find("B-16")!.MaxLevel);
        foreach (var card in RandomCatalog.Cards)
        {
            Assert.Equal(card.Quality switch { "B" => 3, "A" => 5, "S" => 8, _ => -1 }, card.Cost);
            Assert.Contains(card.Category, RandomBuffCategories.All);
            if (card.SecondaryCategory is { } secondary)
            {
                Assert.Contains(secondary, RandomBuffCategories.All);
                Assert.NotEqual(card.Category, secondary);
            }
            Assert.Equal(card.MaxLevel, card.LevelDescriptions.Count);
            for (var level = 1; level <= card.MaxLevel; level++)
            {
                Assert.Equal(card.Cost, card.View(level).Cost);
                Assert.False(string.IsNullOrWhiteSpace(card.View(level).DetailedDescription));
            }
        }
        Assert.Equal(5, RandomCatalog.Find("死亡遗产大礼包")!.Cost);
        Assert.Equal(8, RandomCatalog.Find("人形保险箱")!.Cost);
        Assert.Equal("团队", RandomCatalog.Find("继承遗志")!.Scope);
    }

    [Fact]
    public void Performance_is_immediate_capped_and_deduplicated_with_partial_kill_reward()
    {
        var match = Start(null, "p");
        Assert.Equal(4, match.View("p", true)!.Coupons);
        Assert.Equal(new CouponAward(1, 1), match.AwardPerformance("p", RandomPerformanceEvent.Assist, "death1"));
        Assert.Equal(new CouponAward(0, 1), match.AwardPerformance("p", RandomPerformanceEvent.Assist, "death1"));
        match.AwardPerformance("p", RandomPerformanceEvent.Plant, "plant");
        match.AwardPerformance("p", RandomPerformanceEvent.Death, "death2");
        Assert.Equal(new CouponAward(1, 4), match.AwardPerformance("p", RandomPerformanceEvent.Kill, "death3"));
        Assert.Equal(new CouponAward(0, 4), match.AwardPerformance("p", RandomPerformanceEvent.Defuse, "defuse"));
        Assert.Equal(8, match.View("p", true)!.Coupons);
        match.ObservePlayer(new("p", "重连", 3));
        Assert.Equal(4, match.View("p", true)!.PerformanceCoupons);
        Assert.False(match.BeginRound(1, ["p"]));
        Assert.Equal(8, match.View("p", true)!.Coupons);
        match.EndRound(1);
        Assert.Equal(default, match.AwardPerformance("p", RandomPerformanceEvent.Kill, "after"));
        match.BeginRound(2, ["p"]);
        Assert.Equal(new CouponAward(2, 2), match.AwardPerformance("p", RandomPerformanceEvent.Kill, "death3"));
        Assert.Equal(14, match.View("p", true)!.Coupons);
    }

    [Fact]
    public void Free_card_consumes_purchase_and_retained_lock_survives_other_purchase_and_reroll()
    {
        var pool = Pool();
        pool[0] = pool[0] with { Cost = 0 };
        var match = Start(pool, "p");
        var view = match.View("p", true)!;
        Assert.True(match.SetLock("p", "card1", view.Revision, true).Success);
        view = match.View("p", true)!;
        Assert.True(match.Purchase("p", "card0", view.Revision, true).Success);
        Assert.Equal(4, match.View("p", true)!.Coupons);
        Assert.False(match.Purchase("p", "card0", match.View("p", true)!.Revision, true).Success);
        Assert.True(match.Purchase("p", "card2", match.View("p", true)!.Revision, true).Success);
        Assert.False(match.Purchase("p", "card1", match.View("p", true)!.Revision, true).Success);
        match.EndRound(1); match.BeginRound(2, ["p"]);
        view = match.View("p", true)!;
        Assert.Equal("card1", view.LockedKey);
        var previous = view.Offers.Select(card => card.Key).ToArray();
        Assert.True(match.Reroll("p", view.Revision, true).Success);
        view = match.View("p", true)!;
        Assert.Equal(["card1"], previous.Intersect(view.Offers.Select(card => card.Key)));
        Assert.True(match.Purchase("p", "card1", view.Revision, true).Success);
        Assert.Empty(match.View("p", true)!.LockedKey);
    }

    [Theory]
    [InlineData(1, 65, 30, 5)]
    [InlineData(8, 65, 30, 5)]
    [InlineData(9, 45, 40, 15)]
    [InlineData(16, 45, 40, 15)]
    [InlineData(17, 30, 45, 25)]
    [InlineData(24, 30, 45, 25)]
    public void Quality_weights_follow_total_rounds(int round, int b, int a, int s)
    {
        var weights = RandomMatch.QualityWeights(round);
        Assert.Equal(3, weights.Count);
        Assert.Equal(new[] { b, a, s }, new[] { "B", "A", "S" }.Select(key => weights[key]));
    }

    [Fact]
    public void Paid_rerolls_preserve_a_lock_in_its_original_slot_and_restart_the_price_next_round()
    {
        var match = new RandomMatch(Pool(), roll: () => 0, roundCoupons: 12);
        match.Start();
        match.BeginRound(1, ["p"]);
        var view = match.View("p", true)!;
        var locked = view.Offers[1].Key;
        Assert.True(match.SetLock("p", locked, view.Revision, true).Success);
        foreach (var balance in new[] { 12, 11, 9 })
        {
            var before = match.View("p", true)!;
            Assert.True(match.Reroll("p", before.Revision, true).Success);
            var after = match.View("p", true)!;
            Assert.Equal(locked, after.Offers[1].Key);
            Assert.Equal(balance, after.Coupons);
            Assert.Equal([locked], before.Offers.Select(x => x.Key).Intersect(after.Offers.Select(x => x.Key)));
        }
        match.EndRound(1);
        match.BeginRound(2, ["p"]);
        Assert.True(match.Reroll("p", match.View("p", true)!.Revision, true).Success);
        Assert.Equal(21, match.View("p", true)!.Coupons);
        Assert.Equal(1, match.View("p", true)!.RerollCost);
    }

    [Fact]
    public void End_of_round_cash_respects_the_wallet_and_leaves_native_teamkill_fines_configured()
    {
        Assert.Equal(5750, RandomRoundCash.EndBalance(0, 16000));
        Assert.Equal(11250, RandomRoundCash.EndBalance(5500, 16000));
        Assert.Equal(16000, RandomRoundCash.EndBalance(14000, 16000));
        Assert.Equal("0", RandomRoundCash.ModeSettings.Single(setting => setting.Name == "mp_startmoney").DefaultValue);
        Assert.Equal("0", RandomRoundCash.ModeSettings.Single(setting => setting.Name == "cash_team_per_dead_enemy").DefaultValue);
        Assert.DoesNotContain(RandomRoundCash.ModeSettings, setting => setting.Name is "cash_player_killed_teammate" or "mp_playercashawards");
    }

    [Fact]
    public void Base_upgrades_are_independent_repeatable_and_follow_the_player_across_halftime()
    {
        var match = new RandomMatch(Pool(), roll: () => 0, roundCoupons: 10);
        match.Start();
        match.ObservePlayer(new("p", "玩家", 2));
        match.BeginRound(12, ["p"]);
        var before = match.View("p", true)!;
        Assert.False(match.UpgradeBase("p", RandomBaseStat.Speed, before.Revision, false).Success);
        Assert.True(match.UpgradeBase("p", RandomBaseStat.Speed, before.Revision, true).Success);
        Assert.False(match.UpgradeBase("p", RandomBaseStat.Speed, before.Revision, true).Success);
        Assert.True(match.UpgradeBase("p", RandomBaseStat.Speed, match.View("p", true)!.Revision, true).Success);
        Assert.True(match.UpgradeBase("p", RandomBaseStat.Health, match.View("p", true)!.Revision, true).Success);
        Assert.True(match.UpgradeBase("p", RandomBaseStat.Damage, match.View("p", true)!.Revision, true).Success);
        var view = match.View("p", true)!;
        Assert.Equal(new RandomBaseLevels(2, 1, 1), view.BaseLevels);
        Assert.Equal(5, view.Coupons);
        Assert.True(view.CanPurchase);
        Assert.Equal(260, RandomAttributes.UpgradedSpeed(250, view.BaseLevels.Speed));
        Assert.Equal(112, RandomAttributes.UpgradedHealth(100, view.BaseLevels.Health));
        Assert.Equal(106.09f, RandomAttributes.UpgradedDamage(100, 2), 3);
        match.EndRound(12);
        match.ObservePlayer(new("p", "玩家", 3));
        match.BeginRound(13, ["p"]);
        Assert.Equal(view.BaseLevels, match.View("p", true)!.BaseLevels);
        Assert.True(match.UpgradeBase("p", RandomBaseStat.Speed, match.View("p", true)!.Revision, true).Success);
        Assert.Equal(12, match.View("p", true)!.Coupons);
    }

    [Fact]
    public void Empty_quality_renormalizes_and_small_pool_cannot_charge_for_reroll()
    {
        var match = Start(Pool(4).Select(card => card with { Quality = "S" }).ToArray(), "p");
        var view = match.View("p", true)!;
        Assert.Equal(3, view.Offers.Count);
        Assert.All(view.Offers, card => Assert.Equal("S", card.Quality));
        Assert.False(view.CanReroll);
        Assert.False(match.Reroll("p", view.Revision, true).Success);
        Assert.Equal(4, match.View("p", true)!.Coupons);
    }

    [Fact]
    public void Team_upgrade_releases_maxed_locks_and_follows_halftime_but_not_voluntary_switch()
    {
        var card = Pool(1)[0] with { Key = "team", Scope = "团队" };
        var match = Start([card, .. Pool(5)], "p", "q");
        var view = match.View("q", true)!;
        Assert.True(match.SetLock("q", "team", view.Revision, true).Success);
        Assert.True(match.DebugChange(new("give", "p", "team", 2)).Success);
        Assert.Equal(2, match.Level("q", "team"));
        Assert.Empty(match.View("q", true)!.LockedKey);
        Assert.Equal(3, match.View("q", true)!.Offers.Count);
        match.EndRound(1);
        match.ObservePlayer(new("p", "p", 3));
        match.ObservePlayer(new("q", "q", 3));
        match.BeginRound(13, ["p", "q"]);
        Assert.Equal(2, match.Level("p", "team"));
        match.ObservePlayer(new("p", "p", 2));
        Assert.Equal(0, match.Level("p", "team"));
        Assert.Equal(2, match.Level("q", "team"));
    }

    [Fact]
    public void Reservations_commit_only_success_release_on_failure_exception_cancel_and_end_round()
    {
        var match = Start(null, "p");
        Assert.True(match.DebugChange(new("give", "p", "grenade_refund")).Success);
        Assert.True(match.TryReserve("p", "grenade_refund", 1, 6, 0, out var first));
        Assert.False(match.TryReserve("p", "grenade_refund", 1, 6, 0, out _));
        Assert.False(match.Complete(first, () => false, 0));
        Assert.Equal(0, match.Usage("p", "grenade_refund").Pending);
        Assert.True(match.TryReserve("p", "grenade_refund", 1, 6, 0, out first));
        Assert.Throws<InvalidOperationException>(() => match.Complete(first, () => throw new InvalidOperationException(), 0));
        Assert.True(match.TryReserve("p", "grenade_refund", 1, 6, 0, out first));
        match.EndRound(1);
        Assert.Equal(0, match.Usage("p", "grenade_refund").Pending);
        Assert.False(match.Complete(first, () => throw new Exception("must not execute"), 0));
        match.BeginRound(2, ["p"]);
        Assert.True(match.TryReserve("p", "grenade_refund", 3, 6, 0, out first));
        Assert.True(match.Complete(first, () => true, 1));
        Assert.Equal(1, match.Usage("p", "grenade_refund").Used);
        Assert.False(match.TryReserve("p", "grenade_refund", 3, 6, 6, out _));
        Assert.True(match.TryReserve("p", "grenade_refund", 3, 6, 7, out first));
        match.Cancel(first);
        Assert.Equal(1, match.Usage("p", "grenade_refund").Used);
    }

    [Fact]
    public void Debug_edits_preserve_used_quota_and_explicit_reset_cancels_pending_tasks()
    {
        var medkit = new BuffDefinition(RandomCatalog.Medkit, "D-2", "口袋急救包", "防御", "急救", "残血急救", 3);
        var match = Start([medkit, RandomCatalog.Find("smoke_train")!], "p");
        Assert.True(match.DebugChange(new("give", "p", RandomCatalog.Medkit, 3)).Success);
        Assert.Equal(50, match.HealAfterDamage("p", 25, 100, true));
        Assert.True(match.DebugChange(new("set", "p", RandomCatalog.Medkit, 1)).Success);
        Assert.Equal(25, match.HealAfterDamage("p", 25, 100, true));
        Assert.True(match.DebugChange(new("reset", "p", RandomCatalog.Medkit)).Success);
        Assert.Equal(40, match.HealAfterDamage("p", 25, 100, true));
        Assert.True(match.DebugChange(new("give", "p", "smoke_train")).Success);
        Assert.True(match.TryReserve("p", "smoke_train", 1, 0, 0, out var pending));
        Assert.True(match.DebugChange(new("remove", "p", "smoke_train")).Success);
        Assert.False(match.IsPending(pending));
        var before = match.View("p", true)!;
        Assert.False(match.DebugChange(new("set", "p", RandomCatalog.Reload, 2, before.Revision - 1)).Success);
        Assert.Equal(4, match.View("p", true)!.Coupons);
        Assert.False(match.DebugChange(new("give", "missing", RandomCatalog.Reload)).Success);
    }

    [Fact]
    public void Supply_channels_are_independent_and_reset_releases_all_channels()
    {
        var match = Start(null, "p");
        Assert.True(match.DebugChange(new("give", "p", "arsenal")).Success);
        Assert.True(match.TryReserve("p", "arsenal", 1, 0, 0, out var round, channel: "round"));
        Assert.True(match.Complete(round, () => true, 0));
        Assert.False(match.TryReserve("p", "arsenal", 1, 0, 0, out _, channel: "round"));
        Assert.True(match.TryReserve("p", "arsenal", 1, 0, 0, out var empty, channel: "empty"));
        Assert.True(match.DebugChange(new("reset", "p", "arsenal")).Success);
        Assert.False(match.IsPending(empty));
        Assert.Equal(0, match.Usage("p", "arsenal", "round").Used);
        Assert.Equal(0, match.Usage("p", "arsenal", "empty").Pending);
    }

    [Fact]
    public void Shared_flash_quota_caps_both_cards_and_reset_restores_only_selected_consumption()
    {
        var partner = new BuffDefinition("flash_partner", "A-7", "闪光股东", "资源", "闪光", "闪光补给", 1);
        var match = Start([partner, RandomCatalog.Find("flash_chain")!], "p");
        match.DebugChange(new("give", "p", "flash_partner"));
        match.DebugChange(new("give", "p", "flash_chain"));
        Assert.True(match.TryUse("p", "flash_partner", 1, 0, 0));
        Assert.True(match.TryUse("p", "flash_chain", 2, 0, 0));
        Assert.True(match.TryReserve("p", "flash_chain", 2, 0, 0, out var pending));
        Assert.False(match.TryReserve("p", "flash_chain", 2, 0, 0, out _));
        match.ResetUsage("p", "flash_partner");
        Assert.True(match.IsPending(pending));
        Assert.True(match.TryUse("p", "flash_partner", 1, 0, 0));
        Assert.True(match.Complete(pending, () => true, 0));
        Assert.Equal(2, match.Usage("p", "flash_chain").Used);
    }

    [Fact]
    public void Pending_cooldown_effect_cannot_reserve_another_effect_before_first_completes()
    {
        var match = Start(null, "p");
        match.DebugChange(new("give", "p", "grenade_refund"));
        Assert.True(match.TryReserve("p", "grenade_refund", 3, 6, 0, out var pending));
        Assert.False(match.TryReserve("p", "grenade_refund", 3, 6, 0.1, out _));
        Assert.True(match.Complete(pending, () => true, 1));
        Assert.False(match.TryReserve("p", "grenade_refund", 3, 6, 6.9, out _));
        Assert.True(match.TryReserve("p", "grenade_refund", 3, 6, 7, out _));
    }

    [Fact]
    public void Extra_jump_usage_survives_reconnect_and_card_edits_but_landing_or_reset_restores_it()
    {
        var match = Start(null, "p");
        match.DebugChange(new("give", "p", "extra_jump", 3));
        match.SetExtraJumpsUsed("p", 2);
        match.ObservePlayer(new("p", "重连", 2));
        match.DebugChange(new("set", "p", "extra_jump", 1));
        Assert.Equal(2, match.ExtraJumpsUsed("p"));
        match.DebugChange(new("reset", "p", "extra_jump"));
        Assert.Equal(0, match.ExtraJumpsUsed("p"));
        match.SetExtraJumpsUsed("p", 1);
        match.SetExtraJumpsUsed("p", 0);
        Assert.Equal(0, match.ExtraJumpsUsed("p"));
    }

    [Fact]
    public void Tank_growth_caps_at_five_and_health_stays_within_total_limit()
    {
        var match = Start(null, "p");
        match.DebugChange(new("give", "p", RandomCatalog.Tank));
        for (var i = 0; i < 5; i++) Assert.True(match.AddGrowth("p", RandomCatalog.Tank));
        Assert.False(match.AddGrowth("p", RandomCatalog.Tank));
        Assert.Equal(250, RandomAttributes.MaxHealth(100, true, match.Growth("p", RandomCatalog.Tank)));
        Assert.Equal(150, RandomAttributes.MaxHealth(100, true, 0));
        Assert.Equal(100, RandomAttributes.MaxHealth(100, false, 5));
        match.DebugChange(new("remove", "p", RandomCatalog.Tank));
        Assert.Equal(0, match.Growth("p", RandomCatalog.Tank));
    }

    [Fact]
    public void Movement_combines_flat_speed_and_base_percentages_before_the_walking_ceiling()
    {
        Assert.Equal(365, RandomAttributes.ApplyBaseModifiers(250, 40, 0.10f + 0.20f), 3);
        Assert.Equal(437.5f, RandomAttributes.Speed(250, false, false, 0, 0, false, 0, false, true, true), 3);
        Assert.Equal(407.5f, RandomAttributes.Speed(250, true, false, 0, 0, false, 0, false, true, true), 3);
        Assert.Equal(675, RandomAttributes.Speed(250, false, true, 5, 2, true, 2, true, true, true), 3);
        Assert.Equal(750, RandomAttributes.Speed(500, false, true, 5, 2, true, 2, true, true, true), 3);
        Assert.Equal(125, RandomAttributes.Speed(100, true, false, 0, 0, false, 0, false, false, true), 3);
        Assert.Equal(88, RandomAttributes.Speed(100, true, false, 0, 0, false, 0, false, false, false), 3);
    }

    [Theory]
    [InlineData(0.8f, -0.5f, 0.4f)]
    [InlineData(1.2f, -0.9f, 0.3f)]
    [InlineData(1.2f, 2f, 2.4f)]
    public void Body_scale_clamps_relative_to_the_original_pawn_size(float original, float change, float expected)
    {
        Assert.Equal(expected, RandomAttributes.BodyScale(original, change), 3);
    }

    [Theory]
    [InlineData(5, false, 0.16f, 94f)]
    [InlineData(5, true, 0.16f, 84f)]
    [InlineData(0, true, 0.10f, 80f)]
    public void Attacker_and_defender_gun_modifiers_are_both_based_on_the_original_hit(
        int growth, bool light, float reduction, float expected)
    {
        Assert.Equal(expected, RandomAttributes.GunDamage(100, growth, light, reduction), 3);
    }

    [Theory]
    [InlineData(0, 262.5f, 1.15f)]
    [InlineData(1, 275f, 1.35f)]
    [InlineData(5, 325f, 2.15f)]
    public void Light_engine_growth_adds_five_percent_speed_and_twenty_percent_knife_damage(
        int stacks, float expectedSpeed, float expectedKnife)
    {
        Assert.Equal(expectedSpeed, RandomAttributes.Speed(250, false, true, stacks, 0, false, 0, false, false, true), 3);
        Assert.Equal(expectedKnife, RandomAttributes.LightKnifeDamage(stacks), 3);
    }

    [Theory]
    [InlineData(0, 40, 0)]
    [InlineData(1, 9.99, 0)]
    [InlineData(1, 10, 0.10)]
    [InlineData(1, 60, 0.50)]
    [InlineData(2, 7.99, 0)]
    [InlineData(2, 8, 0.10)]
    [InlineData(2, 80, 0.60)]
    [InlineData(3, 6, 0.10)]
    [InlineData(3, 42, 0.70)]
    [InlineData(3, 48, 0.75)]
    public void Thick_skin_uses_its_level_timing_and_cap(int level, double seconds, float expected)
    {
        Assert.Equal(expected, RandomAttributes.TimeDamageReduction(level, seconds), 3);
    }

    [Fact]
    public void Death_insurance_blocks_for_half_a_second_but_not_in_a_new_round()
    {
        var window = DeathInsuranceWindow.AfterSave(4, 60);
        Assert.True(window.Blocks(4, 60));
        Assert.True(window.Blocks(4, 60.499));
        Assert.False(window.Blocks(4, 60.5));
        Assert.False(window.Blocks(5, 60.25));
    }

    [Fact]
    public void Returning_in_new_round_resets_jumps_without_minting_historical_round_coupons()
    {
        var match = Start(null, "p");
        match.DebugChange(new("give", "p", "extra_jump", 3));
        match.SetExtraJumpsUsed("p", 2);
        match.EndRound(1); match.BeginRound(2, []);
        match.ObservePlayer(new("p", "重连", 2));
        Assert.Equal(0, match.ExtraJumpsUsed("p"));
        Assert.Equal(4, match.View("p", true)!.Coupons);
    }

    [Fact]
    public void Reading_usage_does_not_create_a_counter_or_change_revision()
    {
        var match = Start(null, "p");
        var before = match.View("p", true)!;
        Assert.Equal(default, match.Usage("p", "smoke_train"));
        Assert.Equal(before.Revision, match.View("p", true)!.Revision);
        match.DebugChange(new("give", "p", "smoke_train"));
        var generation = match.Usage("p", "smoke_train").Generation;
        Assert.True(match.TryReserve("p", "smoke_train", 1, 0, 0, out _));
        Assert.Equal(generation, match.Usage("p", "smoke_train").Generation);
    }
}
