using CaotaiCup.Contracts;
using CaotaiCup.Gamemodes.Random;
using CaotaiCup.Features.InGameMenu;
using Xunit;

namespace CaotaiCup.GamePlugin.Tests;

public sealed class RandomSaleTests
{
    private const string Player = "buyer";

    private static BuffDefinition Card(string key, int cost, int levels = 1, bool active = false, string scope = "个人") =>
        new(key, "B-1", key, "资源", "简述", "详情", levels, cost) { Active = active, Scope = scope };

    private static RandomMatch Start(int perRound, params BuffDefinition[] cards)
    {
        var match = new RandomMatch(cards, shuffle: _ => { }, roll: () => 0, roundCoupons: perRound);
        match.Start();
        match.ObservePlayer(new(Player, Player, 2));
        match.BeginRound(1, [Player]);
        return match;
    }

    private static RandomPlayerView View(RandomMatch match) => match.View(Player, true)!;

    private static void Buy(RandomMatch match, string key) =>
        Assert.True(match.Purchase(Player, key, View(match).Revision, window: true).Success);

    [Theory]
    [InlineData(1, 3)]
    [InlineData(2, 5)]
    public void Sale_returns_half_the_actual_total_and_frees_the_active_slot(int levels, int refund)
    {
        var match = Start(20, Card("ability", 5, levels: 2, active: true));
        Buy(match, "ability");
        if (levels == 2)
        {
            match.EndRound(1);
            match.BeginRound(2, [Player]);
            Buy(match, "ability");
        }

        var before = View(match);
        Assert.Equal<long?>(refund, Assert.Single(before.Owned).SaleCouponDelta);
        Assert.True(match.Sell(Player, "ability", before.Revision, freeze: true).Success);

        var after = View(match);
        Assert.Equal(before.Coupons + refund, after.Coupons);
        Assert.Equal(before.PurchasesRemaining, after.PurchasesRemaining);
        Assert.Empty(after.Owned);
        Assert.Empty(after.ActiveBindings);
        Assert.False(match.Sell(Player, "ability", before.Revision, freeze: true).Success);
        Assert.DoesNotContain(after.Offers, card => card.Key == "ability");
    }

    [Theory]
    [InlineData(3, true, false, "退牌 · 返还 3 券")]
    [InlineData(-7, true, true, "确认退牌 · 归还 7 券")]
    [InlineData(-7, false, false, "余额不足 · 需归还 7 券")]
    public void Sale_button_explains_its_actual_coupon_change(long delta, bool available, bool confirming, string label)
    {
        Assert.Equal(label, RandomMenuPresentation.SaleLabel(delta, available, confirming));
    }

    [Fact]
    public void Negative_price_sale_claws_back_the_credit_and_can_be_purchased_again()
    {
        var match = Start(4, Card("rebate", -7), Card("purchase", 8));
        Buy(match, "rebate");
        Assert.Equal(11, View(match).Coupons);
        Assert.Equal<long?>(-7, Assert.Single(View(match).Owned).SaleCouponDelta);
        Buy(match, "purchase");

        var before = View(match);
        var denied = match.UndoPurchase(Player, "rebate", before.Revision, freeze: true);
        Assert.False(denied.Success);
        Assert.Contains("归还 7", denied.Message);
        Assert.Contains("目前有 3", denied.Message);
        Assert.Equal(before.Revision, View(match).Revision);
        Assert.False(match.Sell(Player, "rebate", before.Revision, freeze: true).Success);
        Assert.Equal(3, View(match).Coupons);
        Assert.Contains(View(match).Owned, card => card.Key == "rebate");

        match.EndRound(1);
        match.BeginRound(2, [Player]);
        Assert.True(match.Sell(Player, "rebate", View(match).Revision, freeze: true).Success);
        Assert.Equal(0, View(match).Coupons);
        match.EndRound(2);
        match.BeginRound(3, [Player]);
        Buy(match, "rebate");
        Assert.Equal(11, View(match).Coupons);
    }

    [Fact]
    public void Free_levels_team_cards_and_the_live_phase_cannot_generate_coupons()
    {
        var match = Start(20, Card("mixed", 5, levels: 3), Card("team", 5, scope: "团队"));
        Assert.True(match.DebugChange(new("give", Player, "mixed", 2)).Success);
        Buy(match, "mixed");
        Buy(match, "team");
        Assert.Equal<long?>(3, View(match).Owned.Single(c => c.Key == "mixed").SaleCouponDelta);
        Assert.Null(View(match).Owned.Single(c => c.Key == "team").SaleCouponDelta);

        var before = View(match);
        Assert.False(match.Sell(Player, "mixed", before.Revision, freeze: false).Success);
        Assert.False(match.Sell(Player, "team", before.Revision, freeze: true).Success);
        Assert.True(match.DebugChange(new("set", Player, "mixed", 2)).Success);
        Assert.True(match.DebugChange(new("set", Player, "mixed", 3)).Success);

        before = View(match);
        Assert.Equal<long?>(0, before.Owned.Single(c => c.Key == "mixed").SaleCouponDelta);
        Assert.True(match.Sell(Player, "mixed", before.Revision, freeze: true).Success);
        Assert.Equal(before.Coupons, View(match).Coupons);
    }
}
