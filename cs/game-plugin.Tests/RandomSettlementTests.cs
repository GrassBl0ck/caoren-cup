using CaorenCup.Contracts;
using CaorenCup.Gamemodes.Random;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class RandomSettlementTests
{
    private const string Player = "76561198000000001";

    private static RandomMatch Create(int round = 1, Func<double>? roll = null)
    {
        var match = new RandomMatch(shuffle: _ => { }, roll: roll ?? (() => 0), roundCoupons: 12);
        match.Start();
        match.ObservePlayer(new(Player, "小明", round <= 12 ? 2 : 3));
        match.BeginRound(round, [Player]);
        return match;
    }

    private static RandomPlayerView Page(RandomMatch match) => match.View(Player, true)!;

    [Fact]
    public void Report_uses_actual_partial_rewards_not_nominal_values_and_never_pays_twice()
    {
        var match = Create(3);
        var locked = Page(match).Offers[0];
        Assert.True(match.SetLock(Player, locked.Key, Page(match).Revision, true).Success);
        Assert.True(match.EndFreeze());
        Assert.True(match.Plant(Player));
        Assert.False(match.Plant(Player));
        match.AwardPerformance(Player, RandomPerformanceEvent.Plant, "plant");
        match.AwardPerformance(Player, RandomPerformanceEvent.Assist, "one");
        match.AwardPerformance(Player, RandomPerformanceEvent.Death, "two");
        Assert.Equal(1, match.AwardPerformance(Player, RandomPerformanceEvent.Kill, "three").Awarded);
        Assert.Equal(0, match.AwardPerformance(Player, RandomPerformanceEvent.Kill, "three").Awarded);
        Assert.True(match.Explode());
        Assert.False(match.Explode());
        Assert.False(match.Defuse(Player, .2f));
        Assert.True(match.EndRound(3, 2));
        var report = match.LastReport!;
        var tickets = Assert.Single(report.Players).Tickets!;
        Assert.Equal(16, tickets.Balance);
        Assert.Equal(4, tickets.Performance);
        Assert.Equal(12, tickets.BaseNext);
        Assert.Contains("击杀 ×1 +1", tickets.Income);
        Assert.Contains("定向升级", tickets.Reminder);
        Assert.Contains(locked.Name, tickets.Reminder);
        Assert.Equal(2, match.Stat(Player, "bombPoints"));
        Assert.False(match.EndRound(3, 2));
        Assert.Same(report, match.LastReport);
        Assert.Single(match.Statements());
        Assert.True(match.BeginRound(4, [Player]));
        Assert.Equal(28, Page(match).Coupons);
        Assert.Equal(0, match.Stat(Player, "bombPoints"));
        Assert.Equal(16, tickets.Balance);
    }

    [Fact]
    public void Last_round_snapshots_before_expiry_flip_sides_and_exclude_bots_and_spectators()
    {
        var match = Create(23);
        match.ObservePlayer(new("bot:7", "BOT", 3, true));
        match.EndFreeze();
        match.EndRound(23, 3);
        match.BeginRound(24, [Player, "bot:7"]);
        Assert.True(match.DebugChange(new("give", Player, RandomCatalog.HalfLife)).Success);
        Assert.True(match.DebugChange(new("give", Player, RandomCatalog.BlackHole)).Success);
        match.EndFreeze();
        Assert.True(match.TryActivateBlackHole(Player, () => true));
        Assert.True(match.Defuse(Player, 1));
        Assert.False(match.Defuse(Player, .1f));
        var id = new RoundEventId(match.RoundId, RoundEventKind.Damage, 1);
        Assert.True(match.RecordCombat(id, Player, "target", 200));
        Assert.False(match.RecordCombat(id, Player, "target", 200));
        Assert.True(match.EndRound(24, 3));
        var report = match.LastReport!;
        Assert.True(report.Swapped);
        Assert.Equal(2, report.WinningTeam);
        var player = Assert.Single(report.Players);
        Assert.Equal(2, player.Team);
        Assert.Equal(3, match.Stat(Player, "bombPoints"));
        Assert.Equal(200, player.Damage);
        Assert.Equal(0, player.Tickets!.BaseNext);
        Assert.Empty(player.Tickets.Reminder);
        Assert.Contains(player.Cards, c => c.Key == RandomCatalog.HalfLife && c.State == "被动" && c.Description != "");
        Assert.Contains(player.Cards, c => c.Key == RandomCatalog.BlackHole && c.State == "已消耗");
        Assert.Equal(0, match.Level(Player, RandomCatalog.HalfLife));
        match.Stop();
        Assert.Null(match.LastReport);
        Assert.Empty(match.HonorCandidates());
        Assert.Equal(2, player.Cards.Count);
    }

    [Fact]
    public void Sale_and_undo_keep_different_state_and_real_spending()
    {
        var match = Create();
        var card = Page(match).Offers.First(c => c.MaxLevel > 1 && c.Scope == "个人");
        Assert.True(match.Purchase(Player, card.Key, Page(match).Revision, true).Success);
        Assert.True(match.EndFreeze());
        Assert.True(match.EndRound(1, 2));
        match.BeginRound(4, [Player]);
        Assert.True(match.DirectedUpgrade(Player, card.Key, Page(match).Revision, true).Success);
        Assert.True(match.UndoPurchase(Player, card.Key, Page(match).Revision, true).Success);
        Assert.True(match.Sell(Player, card.Key, Page(match).Revision, true).Success);
        Assert.True(match.UpgradeBase(Player, RandomBaseStat.Speed, Page(match).Revision, true).Success);
        match.EndFreeze();
        match.EndRound(4, 3);
        Assert.Equal(0, match.Stat(Player, "directed"));
        Assert.Equal(0, match.Stat(Player, "directedCost"));
        Assert.Equal(1, match.Stat(Player, "sale"));
        Assert.Equal(1, match.Stat(Player, "spent"));
        Assert.Equal((card.Cost + 1) / 2, match.Stat(Player, "refund"));
        var line = Assert.Single(match.LastReport!.Players);
        Assert.Contains("移速 1 级", line.Economy);
        var sold = Assert.Single(line.Cards);
        Assert.Equal("已出售", sold.State);
        Assert.Equal(1, sold.Level);
        Assert.Contains($"投入 {card.Cost} 券", sold.Contribution);
        Assert.All(match.Statements(), row => Assert.True(row.Balanced));
    }

    [Fact]
    public void A_locked_gold_cannot_win_the_three_fresh_golds_achievement()
    {
        var match = Create(17, () => .9999);
        var page = Page(match);
        Assert.All(page.Offers, offer => Assert.Equal("S", offer.Quality));
        Assert.True(match.SetLock(Player, page.Offers[0].Key, page.Revision, true).Success);
        Assert.True(match.Reroll(Player, Page(match).Revision, true).Success);
        Assert.Equal(5, match.Stat(Player, "goldDraw"));
        Assert.Equal(0, match.Stat(Player, "tripleGold"));
        Assert.True(match.SetLock(Player, "", Page(match).Revision, true).Success);
        Assert.True(match.Reroll(Player, Page(match).Revision, true).Success);
        Assert.Equal(1, match.Stat(Player, "tripleGold"));
        match.EndFreeze();
        match.EndRound(17, 2);
        Assert.Contains(match.HonorCandidates(), h => h.Number == 65 && h.Shared);
    }

    [Fact]
    public void A_forced_gold_does_not_count_as_a_natural_draw()
    {
        var match = Create();
        for (int round = 1; round <= 4; round++)
        {
            match.EndFreeze();
            match.EndRound(round, 2);
            match.BeginRound(round + 1, [Player]);
        }
        Assert.Single(Page(match).Offers, offer => offer.Quality == "S");
        Assert.Equal(0, match.Stat(Player, "goldDraw"));
        Assert.Equal(1, match.Stat(Player, "goldGuarantee"));
    }

    [Fact]
    public void Lost_zero_kill_rounds_and_single_clutches_do_not_combine_unrelated_peaks()
    {
        var ledger = new RandomHonorLedger();
        ledger.Finish(new Dictionary<string, long> { ["emptyDamage"] = 500, ["clutchSize"] = 4, ["clutchKills"] = 4 }, false);
        ledger.Finish(new Dictionary<string, long> { ["emptyDamage"] = 1000, ["kill"] = 1 }, true);
        ledger.Finish(new Dictionary<string, long> { ["clutchSize"] = 5, ["clutchKills"] = 3 }, false);
        var current = ledger.Candidates(Player).ToArray();
        Assert.DoesNotContain(current, h => h.Number == 50);
        var clutch = Assert.Single(current, h => h.Number == 6);
        Assert.Equal(5, clutch.Value);
        Assert.Equal(3, clutch.Tie);
        ledger.Finish(new Dictionary<string, long> { ["emptyDamage"] = 400 }, true);
        Assert.Equal(400, Assert.Single(ledger.Candidates(Player), h => h.Number == 50).Value);
    }

    [Fact]
    public void Cumulative_and_one_off_thresholds_are_separate()
    {
        var ledger = new RandomHonorLedger();
        var row = new Dictionary<string, long>
        {
            ["gunKills"] = 10, ["headKills"] = 4, ["honorDamage"] = 2999, ["damage"] = 34000,
            ["wagerTotal"] = 4, ["wagerWon"] = 3, ["firstKillMs"] = 10001,
            ["oneHpSpree"] = 2, ["noGunWin"] = 2, ["shotPeak"] = 300
        };
        ledger.Finish(row, false);
        Assert.Equal(4, Assert.Single(ledger.Candidates(Player)).Number);
        for (int i = 1; i <= 10; i++) ledger.Finish(new Dictionary<string, long>(), false);
        Assert.DoesNotContain(ledger.Candidates(Player), item => item.Number == 3);
        ledger.Finish(new Dictionary<string, long> { ["oneHpSpree"] = 2, ["noGunWin"] = 2 }, false);
        var actual = ledger.Candidates(Player).ToArray();
        Assert.DoesNotContain(actual, item => item.Number is 1 or 56 or 67 or 72);
        Assert.Equal(.4, Assert.Single(actual, item => item.Number == 3).Value);
        Assert.Equal("赏金猎人", Assert.Single(actual, item => item.Number == 55).Title);
    }

    [Fact]
    public void Catalog_preserves_reviewed_numbers_and_all_titles_are_eligible_from_real_metrics()
    {
        var expected = Enumerable.Range(1, 74).Except(new[] { 22, 30, 31, 32, 53, 58 });
        Assert.Equal(expected, RandomHonorLedger.Catalog.Select(rule => rule.Number));
        var metrics = RandomHonorLedger.Catalog.Select(rule => rule.Key).Distinct().ToDictionary(k => k, _ => 100000L);
        metrics["firstKillMs"] = 10000;
        metrics["gunKills"] = 100000;
        metrics["clutchKills"] = 4;
        metrics["kill"] = 0;
        var obtained = new HashSet<int>();
        foreach (bool gold in new[] { false, true })
        {
            var ledger = new RandomHonorLedger();
            for (int i = 0; i < 36; i++) ledger.Draw(.25, gold);
            ledger.Finish(metrics, true);
            metrics["kill"] = 15;
            for (int i = 1; i < 12; i++) ledger.Finish(metrics, false);
            foreach (var award in ledger.Candidates(Player))
            {
                Assert.Equal(award.Category == 6, award.Shared);
                obtained.Add(award.Number);
            }
        }
        Assert.Equal(expected, obtained.Order());
    }
}
