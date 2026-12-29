using CaorenCup.Gamemodes.Chaos;
using CaorenCup.Gamemodes.Random;
using CaorenCup.Features.InGameMenu;
using CaorenCup.Contracts;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class CatalogReplayTests
{
    private static readonly DrawConditions Ready = new(true, true, true, true, true, true, true, true, true);

    [Fact]
    public void Every_card_can_be_bought_in_both_catalog_orders_without_stale_purchases()
    {
        var match = new RandomMatch(shuffle: _ => { }, roll: () => 0);
        const string player = "a";
        long stale = -1;
        RandomPlayerView View() => match.View(player, true)!;
        foreach (var card in RandomCatalog.Cards.Concat(RandomCatalog.Cards.Reverse()))
        {
            var keys = RandomCatalog.Cards.Select(x => x.Key).Prepend(card.Key).Distinct().Take(3);
            var options = new Dictionary<string, string> { ["css_random_cards"] = string.Join(".", keys), ["css_random_income"] = "20" };
            Assert.True(RandomCustomRules.Parse(options, out var custom).Success);
            match.Start(null, custom);
            match.ObservePlayer(new(player, player, 2));
            match.BeginRound(1, [player]);
            var first = View();
            Assert.Equal(20, first.Coupons);
            Assert.Empty(first.Owned);
            Assert.Equal(keys.Order(), first.Offers.Select(o => o.Key).Order());
            Assert.False(match.Reroll(player, first.Revision, true).Success);
            Assert.False(match.Purchase(player, card.Key, stale, true).Success);
            var buy = match.Purchase(player, card.Key, first.Revision, true);
            Assert.True(buy.Success, card.Key + buy.Message);
            var after = View();
            Assert.Equal(20 - card.Cost, after.Coupons);
            Assert.Equal(1, after.PurchasesRemaining);
            Assert.Equal(card.Name, RandomMenuPresentation.CardTitle(Assert.Single(after.Owned)));
            Assert.False(match.Purchase(player, card.Key, after.Revision, true).Success);
            Assert.Equal(card.Scope == "个人", match.UndoPurchase(player, card.Key, after.Revision, true).Success);
            if (card.Scope == "个人")
            {
                Assert.Equal(first.Offers, View().Offers);
                Assert.Equal(20, View().Coupons);
            }
            match.EndFreeze();
            stale = View().Revision;
            Assert.False(match.Exchange(player, stale, true, _ => throw new Exception()).Success);
            match.EndRound(1);
            match.Stop();
            Assert.Null(match.View(player, true));
        }
    }

    [Fact]
    public void Every_reachable_modifier_pair_can_be_scheduled_and_reset()
    {
        var rules = ChaosRules.Current;
        var draft = new ChaosDraft(new(), new Random(121));
        var index = ChaosCombinations.Shared.Value;
        var reached = new HashSet<string>();
        int pairs = 0;
        foreach (var game in rules.Games)
        {
            Assert.Equal(game.Name, RevealCard.From(ChaosPlugin.Card(game)).Title);
            foreach (var mod in rules.Modifiers)
            {
                Assert.Equal(mod.Name, RevealCard.From(ChaosPlugin.Card(mod)).Title);
                var single = draft.Exact(game.Id, [mod.Id], Ready);
                Assert.Equal(index.For(game.Id).Any(x => x.Mask == index.Mask([mod.Id])), single != null);
                Assert.Null(draft.Exact(game.Id, [mod.Id, mod.Id], Ready));
                var opt = index.For(game.Id).FirstOrDefault(x => index.Contains(x.Mask, mod.Id));
                if (opt.Mask == 0) continue;
                var ids = game.Allow.Where(id => index.Contains(opt.Mask, id)).ToArray();
                draft.Reset();
                Assert.True(draft.Schedule(game.Id, ids, Ready));
                Assert.False(draft.Disable(mod.Id, Ready));
                Assert.False(draft.Schedule(game.Id, [mod.Id, mod.Id], Ready));
                var next = Assert.IsType<ChaosSelection>(draft.Next(Ready));
                Assert.Equal(ids, next.Items);
                Assert.Contains(mod.Name, ChaosAdministration.Describe(next));
                draft.Commit(next, 3, Ready);
                Assert.Same(next, draft.Next(Ready));
                draft.Reset();
                Assert.Null(draft.Current);
                Assert.False(draft.SwapNext);
                Assert.True(draft.Disable(mod.Id, Ready));
                Assert.Null(draft.Exact(game.Id, ids, Ready));
                draft.Reset();
                reached.Add(mod.Id);
                pairs++;
            }
        }
        Assert.Equal(56, reached.Count);
        Assert.Equal(1304, pairs);
    }

    [Fact]
    public void Invalid_pool_overrides_are_rejected()
    {
        foreach (var key in new[] { "css_chaos_games", "css_chaos_mods", "css_chaos_weights" })
            foreach (var value in new[] { "", "F01.F01", "M04.M04", "M04.F01", "100.1.0.0.0", "none." })
                Assert.Throws<InvalidDataException>(() => ChaosOptions.Parse(new(), new Dictionary<string, string> { { key, value } }));
        foreach (var value in new[] { "", "nuke.root_bomb", "nuke.nuke.extra_jump", "extra_jump.root_bomb.retired" })
            Assert.False(RandomCustomRules.Parse(new Dictionary<string, string> { { "css_random_cards", value } }, out _).Success);
    }
}
