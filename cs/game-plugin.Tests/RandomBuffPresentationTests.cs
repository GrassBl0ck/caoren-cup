using CaorenCup.Gamemodes.Random;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class RandomBuffPresentationTests
{
    [Theory]
    [InlineData(RandomCatalog.Medkit, 1, 15)]
    [InlineData(RandomCatalog.Medkit, 2, 20)]
    [InlineData(RandomCatalog.Medkit, 3, 25)]
    public void Each_level_keeps_the_absolute_health_trigger_and_current_level_receipt(string key, int level, int amount)
    {
        var definition = RandomCatalog.Cards.Single(card => card.Key == key);
        var view = definition.View(level);

        Assert.Equal(definition.Name, view.Name);
        Assert.Equal(level, view.Level);
        Assert.Equal(3, view.MaxLevel);
        Assert.Equal(definition.Cost, view.Cost);
        Assert.Equal("D", view.Quality);
        Assert.Contains("回复生命", view.SimpleDescription);
        Assert.DoesNotContain("每回合限一次", view.SimpleDescription);
        Assert.DoesNotContain("升级", view.SimpleDescription);
        Assert.DoesNotContain("升级", view.DetailedDescription);
        Assert.DoesNotContain("1/2/3", view.DetailedDescription);
        Assert.Contains($"{amount}点", view.DetailedDescription);
        foreach (var otherAmount in new[] { 15, 20, 25 }.Where(value => value != amount))
            Assert.DoesNotContain($"{otherAmount}点", view.DetailedDescription);

        Assert.Contains("生命较低", view.SimpleDescription);
        Assert.DoesNotContain("半血", view.SimpleDescription);
        Assert.Contains("每回合限1次", view.DetailedDescription);
        Assert.Contains("生命低于50点时", view.DetailedDescription);
    }

    [Fact]
    public void Unique_card_keeps_its_single_level_and_full_trigger_conditions()
    {
        var definition = RandomCatalog.Cards.Single(card => card.Key == RandomCatalog.Ghost);
        var view = definition.View(1);

        Assert.Equal("幽灵快递", view.Name);
        Assert.Equal(1, view.MaxLevel);
        Assert.Equal(definition.Cost, view.Cost);
        Assert.DoesNotContain("每回合限一次", view.SimpleDescription);
        Assert.DoesNotContain("升级", view.SimpleDescription);
        Assert.Contains("被敌人用武器或手投道具击杀", view.DetailedDescription);
        Assert.Contains("在阵亡处生成诱饵弹", view.DetailedDescription);
    }

    [Theory]
    [InlineData("grenade_refund", "手投高爆手雷", "补给1颗")]
    [InlineData("magazine_repeat", "打空弹匣", "自动补满")]
    [InlineData("death_insurance", "敌人的致命伤", "无敌0.5秒")]
    public void Card_faces_explain_the_trigger_and_receipts_keep_exact_details(string key, string trigger, string receipt)
    {
        var card = RandomCatalog.Cards.Single(card => card.Key == key).View(1);
        Assert.Contains(trigger, card.SimpleDescription);
        Assert.Contains(receipt, card.DetailedDescription);
        Assert.DoesNotContain("每回合限一次", card.SimpleDescription);
        Assert.Contains("每回合限1次", card.DetailedDescription);
    }

    [Theory]
    [InlineData("reload_aftercare", "换弹回复护甲。", "直接补")]
    [InlineData("extra_jump", "空中可额外跳一次。", "落地")]
    [InlineData("ammo_coupon", "开枪时有概率返还一发子弹。", "不补备弹")]
    public void Card_text_omits_obvious_explanations(string key, string expected, string redundant)
    {
        var card = RandomCatalog.Find(key)!.View(1);
        Assert.Equal(expected, card.SimpleDescription);
        Assert.DoesNotContain(redundant, card.SimpleDescription);
        Assert.DoesNotContain(redundant, card.DetailedDescription);
    }

    [Fact]
    public void Legacy_explains_which_enemy_kills_trigger_it_without_jargon()
    {
        var card = RandomCatalog.Cards.Single(card => card.Key == "legacy_double").View(1);
        Assert.Contains("被敌人用武器或手投道具击杀", card.SimpleDescription);
        Assert.Contains("用武器或手投道具击杀", card.DetailedDescription);
        Assert.Contains("最多2件", card.DetailedDescription);
        Assert.Contains("每回合限1次", card.DetailedDescription);
    }

    [Theory]
    [InlineData(RandomCatalog.Reload)]
    [InlineData(RandomCatalog.Medkit)]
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
            Assert.Equal(0, after.Coupons);
            Assert.Equal(offer with { SaleCouponDelta = 0 }, Assert.Single(after.Owned));
            Assert.Equal(offer, Assert.Single(Assert.Single(match.AdminSnapshot([]).Players).Owned));
            Assert.True(match.EndRound(level));
        }

        Assert.True(match.BeginRound(4, ["p"]));
        Assert.DoesNotContain(match.View("p", true)!.Offers, card => card.Key == key);

        string levelText(int level) => key == RandomCatalog.Reload
            ? level == 1 ? "15点护甲" : $"{10 * (level - 1)}点生命"
            : $"{10 + level * 5}点生命";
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
