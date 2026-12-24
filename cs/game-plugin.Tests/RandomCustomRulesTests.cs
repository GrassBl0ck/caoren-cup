using CaorenCup.Contracts;
using CaorenCup.Features.InGameMenu;
using CaorenCup.Gamemodes.Random;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class RandomCustomRulesTests
{
    private static RandomCustomRules Parse(params (string Key, string Value)[] overrides)
    {
        var check = RandomCustomRules.Parse(overrides.ToDictionary(x => "css_random_" + x.Key, x => x.Value), out var rules);
        Assert.True(check.Success, check.Message);
        return rules;
    }

    private static RandomMatch Start(RandomCustomRules rules, Func<double>? roll = null)
    {
        var match = new RandomMatch(shuffle: _ => { }, roll: roll ?? (() => 0));
        match.Start(null, rules);
        match.ObservePlayer(new("p", "玩家", 2));
        Assert.True(match.BeginRound(1, ["p"]));
        return match;
    }

    [Theory]
    [InlineData("cards", "")]
    [InlineData("cards", "none")]
    [InlineData("cards", "extra_jump.quick_dash")]
    [InlineData("cards", "extra_jump.quick_dash.tank_engine.extra_jump")]
    [InlineData("cards", "extra_jump.quick_dash.unknown")]
    [InlineData("cards", "extra_jump.quick_dash.tank_engine.")]
    [InlineData("cards", "extra_jump.quick_dash.tank_engine;quit")]
    [InlineData("income", "0")]
    [InlineData("income", "21")]
    [InlineData("income", " 4")]
    [InlineData("cap", "11")]
    [InlineData("buys", "6")]
    [InlineData("free", "-1")]
    [InlineData("exchanges", "11")]
    [InlineData("upgrade", "13")]
    [InlineData("freeze", "14")]
    [InlineData("freeze", "61")]
    [InlineData("extra", "31")]
    [InlineData("damage", "1")]
    public void Invalid_configuration_is_rejected_before_map_validation(string key, string value)
    {
        var provider = new RandomGameModeProvider(() => throw new InvalidOperationException(), () => { }, () => { });
        var settings = new Dictionary<string, string> { ["css_random_" + key] = value };
        Assert.False(provider.ValidateOverrides(settings).Success);
        Assert.False(provider.ValidateStart(new("random", null, 20, settings), Context()).Success);
        Assert.False(provider.Configuration.Custom);
    }

    private static GameModeRuntimeContext Context() => new()
    {
        GetCurrentMap = () => "custom",
        ExecuteServerCommand = _ => { },
        Notify = _ => { }
    };

    [Fact]
    public void Provider_resets_preset_and_announces_missing_tiers_during_warmup()
    {
        var notices = new List<string>();
        var provider = new RandomGameModeProvider(() => GameModeResult.Ok("ok"), () => { }, () => { })
        {
            Announce = notices.Add
        };
        var context = Context();
        var values = new Dictionary<string, string> { ["css_random_cards"] = "quick_dash.tank_engine.light_engine" };
        Assert.True(provider.ValidateStart(new("random", null, 10, values), context).Success);
        values.Clear();
        Assert.True(provider.OnWarmupStarted(context).Success);
        Assert.Contains(notices, text => text.Contains("取消首轮保蓝") && text.Contains("取消保金"));
        Assert.True(provider.Configuration.Custom);
        Assert.True(provider.OnStopped(context).Success);
        Assert.False(provider.Configuration.Custom);
        Assert.False(Parse(("cards", string.Join(".", RandomCatalog.Cards.Select(c => c.Key)))).Custom);
        Assert.False(provider.ValidateOverrides(new Dictionary<string, string>
        {
            ["css_random_free"] = "2", ["CSS_RANDOM_FREE"] = "1"
        }).Success);
        Assert.False(provider.ValidateOverrides(new Dictionary<string, string>
        {
            ["css_random_free"] = new string('0', 2049)
        }).Success);
    }

    [Theory]
    [InlineData(4, 4, 2, 1, 3, 4, false)]
    [InlineData(8, 4, 3, 2, 5, 2, true)]
    [InlineData(3, 2, 2, 1, 1, 6, true)]
    [InlineData(20, 0, 5, 0, 0, 0, true)]
    public void Presets_drive_real_wallet_shop_and_directed_rounds(
        int income, int cap, int buys, int free, int exchanges, int interval, bool custom)
    {
        var rules = Parse(("income", income.ToString()), ("cap", cap.ToString()), ("buys", buys.ToString()),
            ("free", free.ToString()), ("exchanges", exchanges.ToString()), ("upgrade", interval.ToString()));
        Assert.Equal(custom, rules.Custom);
        var match = Start(rules);
        RandomPlayerView View() => match.View("p", true)!;
        var info = match.ShopInfo("p", "", View().Revision)!;
        Assert.Equal(income, View().Coupons);
        Assert.Equal(buys, info.PurchaseLimit);
        Assert.Equal(buys, View().PurchasesRemaining);
        Assert.Equal(interval, info.DirectedInterval);
        for (int i = 0; i < free; i++)
        {
            Assert.Equal(0, View().RerollCost);
            Assert.True(match.Reroll("p", View().Revision, true).Success);
        }
        Assert.Equal(1, View().RerollCost);
        for (int i = 0; i < exchanges; i++)
            Assert.True(match.Exchange("p", View().Revision, true, cost => cost == (i + 1) * 500).Success);
        Assert.False(match.Exchange("p", View().Revision, true, _ => throw new InvalidOperationException()).Success);
        match.EndFreeze();
        for (int i = 0; i < 3; i++) match.AwardPerformance("p", RandomPerformanceEvent.Kill, "kill-" + i);
        Assert.Equal(income + exchanges + cap, View().Coupons);
        match.EndRound(1);
        Assert.True(Assert.Single(match.Statements()).Balanced);
        Assert.Equal(income, Assert.Single(match.LastReport!.Players).Tickets!.BaseNext);
        for (int round = 2; round <= 6; round++)
        {
            Assert.True(match.BeginRound(round, ["p"]));
            Assert.Equal(interval > 0 && round % interval == 0, View().DirectedRound);
            match.EndRound(round);
        }
    }

    [Fact]
    public void Five_distinct_purchases_exhaust_allowance_and_undo_returns_one_slot()
    {
        var match = Start(Parse(("income", "20"), ("buys", "5")));
        RandomPlayerView View() => match.View("p", true)!;
        var purchased = new HashSet<string>();
        for (var slot = 0; slot < 5; slot++)
        {
            var offer = View().Offers[0];
            Assert.True(purchased.Add(offer.Key));
            Assert.True(match.Purchase("p", offer.Key, View().Revision, true).Success);
        }
        Assert.Equal(0, View().PurchasesRemaining);
        Assert.True(match.AllDraftsComplete(["p"]));
        Assert.False(match.Purchase("p", View().Offers[0].Key, View().Revision, true).Success);
        Assert.True(match.UndoPurchase("p", View().Undoable[^1], View().Revision, true).Success);
        Assert.Equal(1, View().PurchasesRemaining);
        Assert.False(match.AllDraftsComplete(["p"]));
    }

    [Fact]
    public void Freeze_duration_and_pool_are_isolated_to_one_match()
    {
        var match = Start(Parse(("cards", "quick_dash.tank_engine.light_engine"), ("freeze", "15"),
            ("extra", "30"), ("upgrade", "2")));
        Assert.Equal(15, match.Settings.FreezeDuration(1));
        Assert.Equal(45, match.Settings.FreezeDuration(2));
        Assert.Equal(60, Parse(("freeze", "60"), ("upgrade", "0")).Economy.FreezeDuration(4));
        var view = match.View("p", true)!;
        Assert.Equal(3, view.Offers.Count);
        Assert.All(view.Offers, card => Assert.Equal("A", card.Quality));
        Assert.False(match.Reroll("p", view.Revision, true).Success);
        Assert.False(match.DebugChange(new("give", "p", "extra_jump")).Success);
        Assert.False(match.ScheduleCardBan("tank_engine").Success);
        match.Stop();
        match.Start();
        Assert.Equal(RandomCatalog.Cards.Count, match.AdminSnapshot([]).Catalog.Count);
        Assert.Equal(25, match.Settings.FreezeDuration(2));
        Assert.Equal(35, match.Settings.FreezeDuration(4));
    }

    [Fact]
    public void Pool_renormalizes_by_available_weights_and_still_guarantees_blue()
    {
        var pool = Parse(("cards", "quick_dash.tank_engine.light_engine.extra_jump"));
        var match = Start(pool, () => .99);
        Assert.Single(match.View("p", true)!.Offers, card => card.Quality == "B");
        var withoutBlue = Parse(("cards", "quick_dash.tank_engine.light_engine.ender_pearl"));
        // After dropping B, the first-round A/S boundary is 30/35, not 30/100.
        Assert.Equal("A", Start(withoutBlue, () => .8).View("p", true)!.Offers[0].Quality);
        Assert.Equal("S", Start(withoutBlue, () => .9).View("p", true)!.Offers[0].Quality);
    }

    [Fact]
    public void Ban_preserves_current_round_then_clears_locks_slots_and_team_ownership_until_stop()
    {
        var match = Start(Parse());
        var view = match.View("p", true)!;
        var locked = view.Offers[0].Key;
        Assert.True(match.SetLock("p", locked, view.Revision, true).Success);
        Assert.True(match.DebugChange(new("give", "p", "quick_dash")).Success);
        Assert.True(match.DebugChange(new("give", "p", "arsenal")).Success);
        foreach (var key in new[] { locked, "quick_dash", "arsenal" })
        {
            Assert.True(match.ScheduleCardBan(key).Success);
            Assert.False(match.ScheduleCardBan(key).Success);
        }
        Assert.Equal(2, match.View("p", true)!.ActiveBindings.Count);
        Assert.Equal(locked, match.View("p", true)!.LockedKey);
        match.EndFreeze();
        match.EndRound(1);
        Assert.DoesNotContain(RandomCatalog.Find(locked)!.Name, Assert.Single(match.LastReport!.Players).Tickets!.Reminder);
        match.BeginRound(2, ["p"]);
        var next = match.View("p", true)!;
        Assert.Empty(next.ActiveBindings);
        Assert.Empty(next.Owned);
        Assert.Empty(next.LockedKey);
        Assert.DoesNotContain(next.Offers, card => card.Key == locked);
        Assert.False(match.DebugChange(new("give", "p", "arsenal")).Success);
        match.Stop();
        match.Start();
        Assert.Equal(RandomCatalog.Cards.Count, match.AdminSnapshot([]).Catalog.Count);
    }

    [Fact]
    public void Administrative_adjustments_balance_without_changing_performance_or_spending()
    {
        var match = Start(Parse());
        var first = match.View("p", true)!;
        Assert.False(match.DebugChange(new("coupons", "p", "", -5, first.Revision)).Success);
        Assert.True(match.DebugChange(new("coupons", "p", "", -3, first.Revision)).Success);
        Assert.False(match.DebugChange(new("coupons", "p", "", 1, first.Revision)).Success);
        var request = new RandomDebugRequest("coupons", "@all", "", 5, 1);
        Assert.True(match.Distribute(request, ["p", "p"], out var recipients).Success);
        Assert.Single(recipients);
        Assert.Equal(6, match.View("p", true)!.Coupons);
        Assert.False(match.Distribute(request with { Level = -1 }, ["p"], out _).Success);
        match.EndFreeze();
        match.EndRound(1);
        var statement = Assert.Single(match.Statements());
        Assert.True(statement.Balanced);
        Assert.Equal(2, statement.Adjustment);
        Assert.Equal(0, statement.Performance);
        Assert.Equal(0, statement.Spent);
        match.BeginRound(2, ["p"]);
        Assert.False(match.Distribute(request, ["p"], out _).Success);
        Assert.Equal(10, match.View("p", true)!.Coupons);
        Assert.Equal(0, RandomAdminMenuPresentation.AdjustAmount(2, -10, true));
        Assert.Equal(-8, RandomAdminMenuPresentation.AdjustAmount(2, -10, false));
        Assert.Equal(int.MaxValue, RandomAdminMenuPresentation.AdjustAmount(int.MaxValue, 1, false));
    }

    [Fact]
    public void Broadcast_grants_keep_higher_levels_and_apply_shared_cards_once_per_team()
    {
        var match = Start(Parse());
        match.ObservePlayer(new("q", "队友", 2));
        match.ObservePlayer(new("r", "对手", 3));
        string[] players = ["p", "q", "r"];
        Assert.True(match.DebugChange(new("give", "p", "extra_jump", 3)).Success);
        var request = new RandomDebugRequest("give", "@all", "extra_jump", 1, 1);
        var partial = match.Distribute(request, players, out var recipients);
        Assert.Contains("2/3", partial.Message);
        Assert.Equal(new[] { "q", "r" }, recipients);
        Assert.Equal(3, match.Level("p", "extra_jump"));
        Assert.False(match.Distribute(request, players, out _).Success);
        Assert.True(match.Distribute(request with { BuffKey = "arsenal" }, players, out var teams).Success);
        Assert.Equal(players, teams);
        Assert.Single(players.Take(2).SelectMany(id => match.View(id, true)!.ActiveBindings));
        Assert.False(match.DebugChange(new("reset", "p", "extra_jump")).Success);
        match.SetExtraJumpsUsed("p", 1);
        Assert.True(match.DebugChange(new("reset", "p", "extra_jump")).Success);
        Assert.Equal(0, match.ExtraJumpsUsed("p"));
    }
}
