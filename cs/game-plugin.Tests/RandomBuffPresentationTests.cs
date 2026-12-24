using CaorenCup.Gamemodes.Random;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class RandomBuffPresentationTests
{
    [Theory]
    [InlineData(1, 15)]
    [InlineData(2, 20)]
    [InlineData(3, 25)]
    public void Healing_receipt_only_shows_the_current_level(int level, int amount)
    {
        var definition = RandomCatalog.Find("friendly_medic")!;
        var view = definition.View(level);
        Assert.Equal(definition.Name, view.Name);
        Assert.Equal(level, view.Level);
        Assert.Equal(3, view.MaxLevel);
        Assert.Equal(definition.Cost, view.Cost);
        Assert.Equal("B", view.Quality);
        Assert.Contains("治疗", view.SimpleDescription);
        Assert.DoesNotMatch("[0-9]", view.SimpleDescription);
        Assert.Contains($"{amount} 生命", view.DetailedDescription);
        foreach (var otherAmount in new[] { 15, 20, 25 }.Where(value => value != amount))
            Assert.DoesNotContain($"{otherAmount} 生命", view.DetailedDescription);
        Assert.Contains("多名射手共享", view.DetailedDescription);
    }

    [Fact]
    public void Ghost_keeps_the_original_key_and_excludes_generated_grenades()
    {
        var definition = RandomCatalog.Find(RandomCatalog.Ghost)!;
        Assert.Equal("死亡遗产大礼包", definition.Name);
        Assert.Equal(3, definition.MaxLevel);
        Assert.Contains("首次被敌人用武器或手投道具直接击杀", definition.View(1).DetailedDescription);
        Assert.Contains("8 颗", definition.View(3).DetailedDescription);
        Assert.Contains("不触发散花", definition.View(3).DetailedDescription);
    }

    [Theory]
    [InlineData("grenade_refund", "手投高爆", "返还 2 颗")]
    [InlineData("magazine_repeat", "打空弹匣", "免费补满")]
    [InlineData("death_insurance", "致命伤", "无敌 0.5 秒")]
    public void Card_faces_explain_the_trigger_and_receipts_keep_exact_details(string key, string trigger, string receipt)
    {
        var card = RandomCatalog.Find(key)!.View(1);
        Assert.Contains(trigger, card.SimpleDescription);
        Assert.Contains(receipt, card.DetailedDescription);
        Assert.Contains("每回合", card.DetailedDescription);
    }

    [Theory]
    [InlineData("extra_jump", "空中可再次跳跃。")]
    [InlineData("ammo_coupon", "开火有概率返还子弹。")]
    [InlineData("smoke_train", "发动后沿走跑路线释放烟雾。")]
    public void Simple_faces_omit_numbers(string key, string expected)
    {
        var card = RandomCatalog.Find(key)!.View(1);
        Assert.Equal(expected, card.SimpleDescription);
        Assert.DoesNotMatch("[0-9]", card.SimpleDescription);
        Assert.Matches("[0-9]", card.DetailedDescription);
    }

    [Fact]
    public void Retired_inheritance_card_is_not_the_new_team_card()
    {
        Assert.Null(RandomCatalog.Find("legacy_double"));
        var team = RandomCatalog.Find("继承遗志")!;
        Assert.Equal(RandomCatalog.TeamRescue, team.Key);
        Assert.Contains("同一队友每回合只能贡献 1 层", team.DetailedDescription);
    }

    [Theory]
    [InlineData("extra_jump")]
    [InlineData("friendly_medic")]
    public void Offers_use_target_level_while_owned_and_admin_snapshots_use_current_level(string key)
    {
        var definition = RandomCatalog.Cards.Single(card => card.Key == key);
        var match = new RandomMatch([definition], shuffle: _ => { }, roundCoupons: definition.Cost);
        match.Start();
        match.ObservePlayer(new RandomPlayerIdentity("p", "玩家", 2));

        for (var level = 1; level <= 3; level++)
        {
            Assert.True(match.BeginRound(level, ["p"]));
            var before = match.View("p", true)!;
            var offer = before.Offers.Single(card => card.Key == key);
            Assert.Equal(level, offer.Level);
            Assert.Contains(levelText(level), offer.DetailedDescription);
            if (level > 1)
            {
                var owned = Assert.Single(before.Owned);
                Assert.Equal(level - 1, owned.Level);
                Assert.Contains(levelText(level - 1), owned.DetailedDescription);
                Assert.Equal(definition.View(level - 1).SimpleDescription, owned.SimpleDescription);
                Assert.Equal(definition.View(level).SimpleDescription, offer.SimpleDescription);
            }
            Assert.True(match.Purchase("p", key, before.Revision, true).Success);
            var after = match.View("p", true)!;
            Assert.Equal(level == 1 ? 3 : 2, offer.Cost);
            Assert.Equal(level - 1, after.Coupons);
            var paid = 3 + (level - 1) * 2;
            var ownedCard = offer with { Cost = definition.Cost };
            Assert.Equal(ownedCard with { SaleCouponDelta = (paid + 1) / 2 }, Assert.Single(after.Owned));
            Assert.Equal(ownedCard, Assert.Single(Assert.Single(match.AdminSnapshot([]).Players).Owned));
            Assert.True(match.EndRound(level));
        }

        Assert.True(match.BeginRound(4, ["p"]));
        Assert.DoesNotContain(match.View("p", true)!.Offers, card => card.Key == key);

        string levelText(int level) => key == "extra_jump"
            ? $"{level} 次空中跳"
            : $"{10 + level * 5} 生命";
    }

    [Fact]
    public void Definitions_without_level_presentations_keep_their_supplied_descriptions()
    {
        var definition = new BuffDefinition("custom", "D-9", "测试卡", "防御", "简洁", "详细", 3);
        var view = definition.View(2);
        Assert.Equal("简洁", view.SimpleDescription);
        Assert.Equal("详细", view.DetailedDescription);
        Assert.Equal("测试卡", view.Name);
        Assert.Equal(2, view.Level);
    }
}
