using CaotaiCup.Contracts;
using CaotaiCup.Gamemodes.Random;
using Xunit;

namespace CaotaiCup.GamePlugin.Tests;

public sealed class RandomShopTests
{
    [Fact]
    public void Returning_buyer_recovers_team_skill_when_a_personal_slot_opens()
    {
        var match = Start();
        Assert.True(match.DebugChange(new("give", Buyer, "arsenal")).Success);
        match.ObservePlayer(new(Buyer, Buyer, 3));
        Assert.Empty(View(match).ActiveBindings);
        foreach (var key in new[] { "quick_dash", "shadow_cloak", "smoke_train" })
            Assert.True(match.DebugChange(new("give", Buyer, key)).Success);
        match.ObservePlayer(new(Buyer, Buyer, 2));
        Assert.Equal(3, View(match).ActiveBindings.Count);
        Assert.True(match.Sell(Buyer, "shadow_cloak", View(match).Revision, true).Success);
        Assert.Equal(["quick_dash", "arsenal", "smoke_train"], View(match).ActiveBindings.Select(b => b.Card.Key));
        Assert.True(match.EndFreeze());
        Assert.True(match.TryUse(Buyer, "arsenal", 1, 0, 1));
        match.ObservePlayer(new(Buyer, Buyer, 1));
        match.ObservePlayer(new(Buyer, Buyer, 2));
        Assert.False(match.TryUse(Buyer, "arsenal", 1, 0, 2));
    }

    [Fact]
    public void Radar_returns_to_revived_buyer_when_no_survivor_can_take_over()
    {
        var match = Start();
        Assert.True(match.DebugChange(new("give", Buyer, "combat_insight")).Success);
        Assert.True(match.EndFreeze());
        Assert.Null(match.TransferRadar(Buyer, []));
        // The plugin checks PawnIsAlive before allowing activation.
        Assert.True(match.TryUse(Buyer, "combat_insight", 1, 0, 1));
        Assert.False(match.TryUse(Buyer, "combat_insight", 1, 0, 2));
    }

    [Fact]
    public void Temporary_radar_carrier_rejoins_then_falls_after_buyer_revives()
    {
        const string radar = "combat_insight";
        var match = Start();
        match.ObservePlayer(new("wing", "wing", 2));
        match.View("wing", true);
        Assert.True(match.DebugChange(new("give", Buyer, radar)).Success);
        Assert.True(match.EndFreeze());
        Assert.Equal("wing", match.TransferRadar(Buyer, ["wing"]));
        match.ObservePlayer(new("wing", "wing", 3));
        Assert.Empty(match.View("wing", false)!.ActiveBindings);
        match.ObservePlayer(new("wing", "wing", 2));
        Assert.Single(match.View("wing", false)!.ActiveBindings);
        Assert.Empty(View(match).ActiveBindings);
        Assert.Equal(Buyer, match.TransferRadar("wing", [Buyer]));
        Assert.Empty(match.View("wing", false)!.ActiveBindings);
        Assert.True(match.TryUse(Buyer, radar, 1, 0, 1));
        Assert.Equal(1, match.Usage("wing", radar).Used);
    }

    [Fact]
    public void Reset_between_attractor_pulses_cancels_only_the_old_cast()
    {
        var match = Start();
        const string key = "attractor";
        Assert.True(match.DebugChange(new("give", Buyer, key)).Success);
        Assert.True(match.EndFreeze());
        var round = match.RoundId;
        var generation = match.Usage(Buyer, key).Generation;
        Assert.True(match.TryUse(Buyer, key, 1, 0, 1));
        Assert.True(match.CanRepeatPull(Buyer, round, generation));
        Assert.True(match.DebugChange(new("reset", Buyer, key)).Success);
        Assert.True(match.TryUse(Buyer, key, 1, 0, 1.2));
        Assert.False(match.CanRepeatPull(Buyer, round, generation));
        var current = match.Usage(Buyer, key).Generation;
        Assert.True(match.CanRepeatPull(Buyer, round, current));
        Assert.True(match.EndRound(1));
        Assert.False(match.CanRepeatPull(Buyer, round, current));
    }

    [Fact]
    public void Oversize_reservations_cannot_wrap_used_or_shared_quota()
    {
        var match = Start();
        const string key = "flash_chain";
        Assert.True(match.DebugChange(new("give", Buyer, key)).Success);
        Assert.True(match.TryUse(Buyer, key, 3, 0, 1));
        Assert.False(match.TryReserve(Buyer, key, 3, 0, 2, out _, int.MaxValue));
        Assert.False(match.TryReserve(Buyer, key, int.MaxValue, 0, 2, out _, int.MaxValue, channel: "other"));
        Assert.Equal(0, match.Usage(Buyer, key).Pending);
        Assert.True(match.TryUse(Buyer, key, 3, 0, 3, 2));
    }

    private const string Buyer = "alice";
    private static RandomMatch Start(string[]? cards = null, int income = 4, Func<double>? roll = null)
    {
        var match = new RandomMatch(cards?.Select(key => RandomCatalog.Find(key)!).ToArray(),
            shuffle: _ => { }, roll: roll ?? (() => 0), roundCoupons: income);
        match.Start();
        match.ObservePlayer(new(Buyer, Buyer, 2));
        match.BeginRound(1, [Buyer]);
        return match;
    }

    private static RandomPlayerView View(RandomMatch match) => match.View(Buyer, true)!;
    private static void Buy(RandomMatch match, string key)
    {
        var result = match.Purchase(Buyer, key, View(match).Revision, true);
        Assert.True(result.Success, result.Message);
    }

    [Fact]
    public void Standard_first_four_rounds_lock_rebuy_exchange_and_restore_directed_upgrade()
    {
        var match = Start();
        var first = View(match);
        var jump = first.Offers.First(card => card.Quality == "B" && card.MaxLevel >= 2);
        Buy(match, jump.Key);
        var bought = View(match);
        Assert.Equal(1, bought.Coupons);
        Assert.True(match.UndoPurchase(Buyer, jump.Key, bought.Revision, true).Success);
        Assert.False(match.UndoPurchase(Buyer, jump.Key, bought.Revision, true).Success);
        Assert.Equal(first.Offers, View(match).Offers);
        Assert.Equal(4, View(match).Coupons);
        Buy(match, jump.Key);
        Assert.Equal(bought.Offers, View(match).Offers);
        var locked = View(match).Offers[1].Key;
        Assert.True(match.SetLock(Buyer, locked, View(match).Revision, true).Success);
        Assert.True(match.SkipDraft(Buyer, View(match).Revision, true).Success);
        for (int round = 2; round <= 4; round++)
        {
            match.EndRound(round - 1);
            match.BeginRound(round, [Buyer]);
            Assert.Equal(locked, View(match).LockedKey);
            Assert.Contains(View(match).Offers, offer => offer.Key == locked);
            Assert.Equal(round == 4 ? 35 : 25, RandomMatch.FreezeSeconds(round));
            Assert.Equal(round == 4, View(match).DirectedRound);
        }
        int wallet = 5750;
        for (int i = 1; i <= 3; i++)
        {
            Assert.Equal(i * 500, View(match).ExchangeCost);
            Assert.True(match.Exchange(Buyer, View(match).Revision, true, price => (wallet -= price) >= 0).Success);
        }
        Assert.False(View(match).CanExchange);
        Assert.False(match.Exchange(Buyer, View(match).Revision, true, _ => throw new InvalidOperationException()).Success);
        Assert.Equal(2750, wallet);
        var before = View(match);
        Assert.Contains(before.DirectedOffers, card => card.Key == jump.Key && card.Cost == 3);
        Assert.False(match.DirectedUpgrade(Buyer, jump.Key, before.Revision, false).Success);
        Assert.True(match.DirectedUpgrade(Buyer, jump.Key, before.Revision, true).Success);
        Assert.Equal(1, View(match).PurchasesRemaining);
        Assert.True(View(match).DirectedUsed);
        Assert.False(match.UndoPurchase(Buyer, jump.Key, View(match).Revision, false).Success);
        Assert.True(match.UndoPurchase(Buyer, jump.Key, View(match).Revision, true).Success);
        Assert.Equal(1, match.Level(Buyer, jump.Key));
        Assert.Equal(2, View(match).PurchasesRemaining);
        Assert.False(View(match).DirectedUsed);
        Assert.Equal(before.Coupons, View(match).Coupons);
        Assert.True(match.DirectedUpgrade(Buyer, jump.Key, View(match).Revision, true).Success);
        Assert.Equal(2, match.Level(Buyer, jump.Key));
        Assert.Equal(before.Coupons - 3, View(match).Coupons);
        match.EndRound(4);
        match.BeginRound(5, [Buyer]);
        Assert.Empty(View(match).Undoable);
        Assert.Empty(View(match).DirectedOffers);
        Assert.All(match.Statements(), row => Assert.True(row.Balanced));
        Assert.Equal(3, match.Statements().Last().Spent);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(8)]
    public void Undo_in_purchase_order_recovers_the_original_page_even_if_the_same_position_was_bought_twice(int size)
    {
        var pool = RandomCatalog.Cards.Where(c => c.Quality == "B").Take(size).Select(c => c.Key).ToArray();
        var match = Start(pool, 20);
        var initial = View(match);
        var first = initial.Offers[0].Key;
        Buy(match, first);
        var second = View(match).Offers[0].Key;
        Buy(match, second);
        Assert.True(match.UndoPurchase(Buyer, first, View(match).Revision, true).Success);
        Assert.True(match.UndoPurchase(Buyer, second, View(match).Revision, true).Success);
        Assert.Equal(initial.Offers, View(match).Offers);
        Assert.Equal(initial.Coupons, View(match).Coupons);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Undo_after_skipping_keeps_a_reserved_card_for_next_round_without_reopening_shop(bool boughtLockedCard)
    {
        var match = Start();
        var first = View(match);
        var bought = first.Offers[0].Key;
        var locked = boughtLockedCard ? bought : first.Offers[1].Key;
        Assert.True(match.SetLock(Buyer, locked, first.Revision, true).Success);
        Buy(match, bought);
        Assert.True(match.SkipDraft(Buyer, View(match).Revision, true).Success);
        var undo = match.UndoPurchase(Buyer, bought, View(match).Revision, true);
        Assert.True(undo.Success);
        Assert.Contains("不再选牌", undo.Message);

        var skipped = View(match);
        Assert.Equal(first.Coupons, skipped.Coupons);
        Assert.Empty(skipped.Offers);
        Assert.Equal(0, skipped.PurchasesRemaining);
        Assert.Equal(locked, skipped.LockedKey);
        Assert.True(match.EndRound(1));
        Assert.True(match.BeginRound(2, [Buyer]));
        Assert.Equal(locked, View(match).LockedKey);
        Assert.Contains(View(match).Offers, card => card.Key == locked);
        Assert.True(match.SetLock(Buyer, "", View(match).Revision, true).Success);
        Assert.Empty(View(match).LockedKey);
    }

    [Fact]
    public void Paid_refresh_survives_undo_and_does_not_reset_the_price_or_history()
    {
        var match = Start(income: 20);
        var card = View(match).Offers[0];
        Buy(match, card.Key);
        var page = View(match).Offers;
        Assert.True(match.Reroll(Buyer, View(match).Revision, true).Success);
        var next = View(match).Offers;
        Assert.True(match.Reroll(Buyer, View(match).Revision, true).Success);
        var refreshed = View(match);
        Assert.DoesNotContain(refreshed.Offers, offer => page.Concat(next).Any(old => old.Key == offer.Key));
        Assert.True(match.UndoPurchase(Buyer, card.Key, refreshed.Revision, true).Success);
        var after = View(match);
        Assert.Equal(refreshed.Offers, after.Offers);
        Assert.Equal(19, after.Coupons);
        Assert.Equal(2, after.RerollCost);
        Assert.Equal(2, after.PurchasesRemaining);
    }

    [Fact]
    public void Initial_only_pity_ignores_a_locked_gold_and_reroll_gold_across_halftime()
    {
        double roll = 0;
        var match = Start(roll: () => roll);
        string? locked = null;
        for (int round = 1; round <= 15; round++)
        {
            if (round > 1)
            {
                match.ObservePlayer(new(Buyer, Buyer, round > 12 ? 3 : 2));
                match.BeginRound(round, [Buyer]);
            }
            var page = View(match);
            Assert.Equal(3, page.Offers.Select(c => c.Key).Distinct().Count());
            Assert.Equal(round % 5 == 0, page.Offers.Any(c => c.Key != locked && c.Quality == "S"));
            if (round == 1)
            {
                roll = .999;
                Assert.True(match.Reroll(Buyer, page.Revision, true).Success);
                locked = View(match).Offers[1].Key;
                Assert.Equal("S", View(match).Offers[1].Quality);
                Assert.True(match.SetLock(Buyer, locked, View(match).Revision, true).Success);
                roll = 0;
            }
            else Assert.Equal(locked, page.LockedKey);
            match.EndRound(round);
        }
    }

    [Fact]
    public void First_hand_guarantee_cannot_be_rerolled_by_reconnecting_or_gaming_a_lock()
    {
        var match = Start(roll: () => .9999);
        var initial = View(match);
        Assert.Equal(2, initial.Offers.Count(c => c.Quality == "S"));
        var blue = Assert.Single(initial.Offers, c => c.Quality == "B");
        Assert.True(match.SetLock(Buyer, blue.Key, initial.Revision, true).Success);
        Buy(match, blue.Key);
        Assert.Empty(View(match).LockedKey);
        match.ObservePlayer(new(Buyer, "重连", 2));
        Assert.True(match.UndoPurchase(Buyer, blue.Key, View(match).Revision, true).Success);
        Assert.Equal(blue.Key, View(match).LockedKey);
        Assert.Equal(initial.Offers, View(match).Offers);
        Assert.Equal(4, View(match).Coupons);
    }

    [Fact]
    public void Base_growth_is_not_limited_to_five_levels_or_two_card_purchases()
    {
        var match = Start(income: 60);
        var offers = View(match).Offers;
        Buy(match, offers[0].Key);
        Buy(match, offers[1].Key);
        for (int level = 1; level <= 8; level++)
        {
            var before = View(match);
            Assert.Equal(0, before.PurchasesRemaining);
            Assert.True(match.UpgradeBase(Buyer, RandomBaseStat.Health, before.Revision, true).Success);
            Assert.Equal(before.Coupons - level, View(match).Coupons);
        }
        Assert.Equal(196, RandomAttributes.UpgradedHealth(100, View(match).BaseLevels.Health));
        Assert.Equal(1.03f * 1.03f * 150, RandomAttributes.GunDamage(RandomAttributes.UpgradedDamage(100, 2), 0, false, 0, 0.5f), 3);
    }

    [Fact]
    public void Very_small_filtered_pool_never_returns_banned_or_duplicate_items()
    {
        var cards = RandomCatalog.Cards.Select(c => c.Key).Except(["quick_dash", "extra_jump"]);
        var match = new RandomMatch(disabled: cards, roll: () => .999);
        match.Start();
        match.ObservePlayer(new(Buyer, Buyer, 2));
        match.BeginRound(1, [Buyer]);
        Assert.Equal(2, View(match).Offers.Count);
        Assert.Contains(View(match).Offers, offer => offer.Quality == "B");
        Assert.False(match.DebugChange(new("give", Buyer, "grenade_reserve")).Success);
        Assert.False(match.Reroll(Buyer, View(match).Revision, true).Success);
        Assert.Equal(4, View(match).Coupons);
    }

    [Fact]
    public void Replacement_refund_reverses_once_and_restores_the_entire_old_skill()
    {
        double roll = 0;
        var match = Start(["quick_dash","shadow_cloak","earth_wall","smoke_train"], 30, () => roll);
        Buy(match, "quick_dash");
        Buy(match, "shadow_cloak");
        match.EndRound(1);
        roll = .99;
        match.BeginRound(2, [Buyer]);
        Buy(match, "earth_wall");
        Buy(match, "quick_dash");
        match.EndRound(2);
        roll = 0;
        match.BeginRound(3, [Buyer]);
        var initial = View(match);
        Assert.True(match.Purchase(Buyer, "smoke_train", initial.Revision, true).Pending);
        Assert.True(match.ResolveActiveChoice(Buyer, "quick_dash", View(match).Revision, true).Success);
        Assert.Equal(initial.Coupons + 4 - 3, View(match).Coupons);
        Assert.Equal("smoke_train", View(match).ActiveBindings[0].Card.Key);
        Assert.True(match.UndoPurchase(Buyer, "smoke_train", View(match).Revision, true).Success);
        var restored = View(match);
        Assert.Equal(initial.Coupons, restored.Coupons);
        Assert.Equal(initial.ActiveBindings, restored.ActiveBindings);
        Assert.Equal(2, match.Level(Buyer, "quick_dash"));
        Assert.True(match.SwapSlots(Buyer, 1, 3, restored.Revision, true).Success);
        Assert.False(match.SwapSlots(Buyer, 1, 3, restored.Revision, true).Success);
        Assert.True(match.Sell(Buyer, "quick_dash", View(match).Revision, true).Success);
        Assert.Equal(initial.Coupons + 4, View(match).Coupons);
        Assert.DoesNotContain(View(match).Offers, card => card.Key == "quick_dash");
        Assert.Equal(new[] { 1, 2 }, View(match).ActiveBindings.Select(x => x.Slot));
    }

    [Fact]
    public void Radar_transfers_only_to_living_teammates_with_an_open_slot_and_never_resets_shared_usage()
    {
        var match = Start(["combat_insight","arsenal","quick_dash","shadow_cloak","smoke_train"], 30, () => .99);
        foreach (var id in new[] { "full", "free", "enemy" })
        {
            match.ObservePlayer(new(id, id, id == "enemy" ? 3 : 2));
            match.View(id, true);
        }
        foreach (var skill in new[] { "quick_dash", "shadow_cloak", "smoke_train" })
            Assert.True(match.DebugChange(new("give", "full", skill)).Success);
        Buy(match, "combat_insight");
        Buy(match, "arsenal");
        Assert.Empty(View(match).Undoable);
        Assert.False(match.Sell(Buyer, "arsenal", View(match).Revision, true).Success);
        Assert.False(match.TryUse("free", "arsenal", 1, 0, 0));
        Assert.True(match.TryUse(Buyer, "arsenal", 1, 0, 0));
        Assert.Equal("free", match.TransferRadar(Buyer, ["full", "enemy", "free"]));
        Assert.False(match.TryUse(Buyer, "combat_insight", 1, 0, 0));
        Assert.False(match.TryUse("full", "combat_insight", 1, 0, 0));
        Assert.True(match.TryUse("free", "combat_insight", 1, 0, 0));
        Assert.Null(match.TransferRadar("free", [Buyer]));
        Assert.False(match.TryUse("free", "combat_insight", 1, 0, 0));
        match.EndRound(1);
        match.BeginRound(2, [Buyer, "full", "free"]);
        Assert.Empty(match.View("free", true)!.ActiveBindings);
        Assert.Equal(2, View(match).ActiveBindings.Count);
        Assert.Null(match.TransferRadar(Buyer, ["full"]));
        Assert.False(match.TryUse("full", "combat_insight", 1, 0, 0));
    }

    [Fact]
    public void Freeze_end_revokes_all_trade_routes_even_with_a_current_revision_and_buy_time_left()
    {
        var match = Start(["quick_dash", "shadow_cloak", "earth_wall"], 30);
        Buy(match, "quick_dash");
        match.EndRound(1);
        match.BeginRound(4, [Buyer]);
        Buy(match, "shadow_cloak");
        var before = View(match);
        Assert.NotEmpty(before.DirectedOffers);
        Assert.True(match.EndFreeze());
        Assert.False(match.EndFreeze());
        var closed = View(match);
        Assert.NotEqual(before.Revision, closed.Revision);
        Assert.Empty(closed.Offers);
        Assert.Empty(closed.Undoable);
        Assert.Empty(closed.DirectedOffers);
        Assert.False(closed.CanExchange || closed.CanUpgradeBase || closed.CanReorder);
        long revision = closed.Revision;
        Assert.False(match.Purchase(Buyer, "earth_wall", revision, true).Success);
        Assert.False(match.Sell(Buyer, "quick_dash", revision, true).Success);
        Assert.False(match.DirectedUpgrade(Buyer, "quick_dash", revision, true).Success);
        Assert.False(match.UndoPurchase(Buyer, "shadow_cloak", revision, true).Success);
        Assert.False(match.SwapSlots(Buyer, 1, 2, revision, true).Success);
        Assert.False(match.SetLock(Buyer, "", revision, true).Success);
        Assert.False(match.UpgradeBase(Buyer, RandomBaseStat.Health, revision, true).Success);
        Assert.False(match.Exchange(Buyer, revision, true, _ => throw new InvalidOperationException()).Success);
        Assert.False(match.Reroll(Buyer, revision, true).Success);
        Assert.Equal(before.Coupons, View(match).Coupons);
        Assert.Equal(before.ActiveBindings, View(match).ActiveBindings);
        Assert.True(match.TryUse(Buyer, "shadow_cloak", 1, 0, 0));
        match.EndRound(4);
        match.BeginRound(5, [Buyer]);
        Assert.True(View(match).CanUpgradeBase);
    }

    [Fact]
    public void Two_undos_restore_independent_slots_even_after_a_base_purchase()
    {
        var match = Start(income: 30);
        var initial = View(match);
        var first = initial.Offers[0];
        var second = initial.Offers[2];
        Buy(match, first.Key);
        Buy(match, second.Key);
        Assert.True(match.UpgradeBase(Buyer, RandomBaseStat.Speed, View(match).Revision, true).Success);
        Assert.True(match.UndoPurchase(Buyer, first.Key, View(match).Revision, true).Success);
        Assert.Equal(1, match.Level(Buyer, second.Key));
        Buy(match, first.Key);
        Assert.Equal(first.Key, View(match).Undoable.Last());
        Assert.True(match.UndoPurchase(Buyer, second.Key, View(match).Revision, true).Success);
        Assert.True(match.UndoPurchase(Buyer, first.Key, View(match).Revision, true).Success);
        Assert.Equal(initial.Offers, View(match).Offers);
        Assert.Equal(29, View(match).Coupons);
        Assert.Equal(1, View(match).BaseLevels.Speed);
    }

    [Theory]
    [InlineData("B-10", 3, 2)]
    [InlineData("B-21", 5, 3)]
    [InlineData("A-25", 8, 5)]
    [InlineData("A-19", 5, 0)]
    [InlineData("S-14", 8, 0)]
    public void Undo_restores_card_and_natural_upgrade_uses_actual_tier(string id, int price, int upgrade)
    {
        var card = RandomCatalog.Find(id)!;
        var match = Start([card.Key], 20);
        Buy(match, card.Key);
        Assert.True(match.UndoPurchase(Buyer, card.Key, View(match).Revision, true).Success);
        Assert.Equal(20, View(match).Coupons);
        Buy(match, card.Key);
        match.EndRound(1);
        match.BeginRound(2, [Buyer]);
        if (upgrade == 0)
        {
            Assert.Empty(View(match).Owned);
            return;
        }
        Assert.Equal(upgrade, Assert.Single(View(match).Offers).Cost);
        Buy(match, card.Key);
        Assert.Equal(40 - price - upgrade, View(match).Coupons);
        Assert.Equal((price + upgrade + 1) / 2, View(match).Owned.Single().SaleCouponDelta);
    }

    [Fact]
    public void Undoing_old_era_refills_other_players_short_pages_and_invalidates_stale_actions()
    {
        var match = Start(["extra_jump", "nuke", "old_era"], income: 20);
        const string other = "bob";
        match.ObservePlayer(new(other, other, 3));
        match.EndRound(1);
        match.BeginRound(2, [Buyer, other]);
        RandomPlayerView Other() => match.View(other, true)!;
        Assert.Equal(3, Other().Offers.Count);

        Buy(match, "old_era");
        var reduced = Other();
        Assert.Equal(2, reduced.Offers.Count);
        Assert.True(match.UndoPurchase(Buyer, "old_era", View(match).Revision, true).Success);

        var restored = Other();
        Assert.Equal(3, restored.Offers.Count);
        Assert.Contains(restored.Offers, offer => offer.Key == "old_era");
        Assert.False(match.Purchase(other, "old_era", reduced.Revision, true).Success);
        Assert.True(match.Purchase(other, "old_era", restored.Revision, true).Success);
        Assert.DoesNotContain(View(match).Offers, offer => offer.Key == "old_era");
    }
}
