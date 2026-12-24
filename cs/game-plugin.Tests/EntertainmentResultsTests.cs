using CaorenCup.Contracts;
using CaorenCup.Features.InGameMenu;
using CaorenCup.Gamemodes.Chaos;
using CaorenCup.Gamemodes.Random;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class EntertainmentResultsTests
{
    private static MatchLine Player(string id, int team = 2) => new(id, "玩家" + id, team, 1, 0, 0, 50);
    private static RoundReport Round(int number, params Moment[] moments) =>
        new(number, 2, "F32", "弹力忍者", "T 3 : 1 CT", "a", "反弹剑气",
            [Player("a"), Player("b"), Player("c", 3), Player("d", 3)], moments);
    private static HonorOffer Honor(int number, string actor, double score, int category = 1, bool shared = false) =>
        new(number, $"奖{number}", category, actor, score, 0, $"贡献 {score}", shared);

    [Fact]
    public void Failed_projection_can_retry_and_duplicate_end_never_reawards_or_redraws()
    {
        var book = new MatchBook();
        book.Start("chaos");
        var report = Round(1, new Moment("bounce", "a", "反弹", 3));
        Assert.Throws<InvalidOperationException>(() => book.Submit(report, _ => throw new InvalidOperationException()));
        Assert.Null(book.Review);
        Assert.Null(book.Featured);
        Assert.Equal(0, book.Score(2));
        Assert.True(book.Submit(report, winner =>
        {
            Assert.Equal(2, winner);
            Assert.Equal(1, book.FeaturedCount("a"));
            return [Honor(3, "a", 2)];
        }));
        var snapshot = book.Review;
        Assert.False(book.Submit(report, _ => throw new InvalidOperationException()));
        Assert.Same(snapshot, book.Review);
        Assert.Equal(1, book.Score(2));
        book.Stop();
        Assert.False(book.Submit(report, _ => []));
        Assert.Null(book.Review);
        Assert.Single(snapshot!.Earned);
        book.Start("random");
        Assert.False(book.Submit(report, _ => []));
        Assert.Equal(0, book.FeaturedCount("a"));
    }

    [Fact]
    public void Highest_priority_survives_dedup_and_unannounced_secret_is_visible_in_recap()
    {
        var book = new MatchBook(new Random(1));
        book.Start("chaos");
        var first = new Moment("S", "a", "罕见事件", 4, true);
        var other = new Moment("A", "b", "未公开事件", 3, true);
        Assert.True(book.Submit(Round(1, first, other, other, new("ordinary", "a", "普通", 1, Rank: 500)), _ => []));
        Assert.Equal(first, book.Featured);
        Assert.Equal(2, book.Review!.Latest.Report.Moments.Count);
        var model = new ResultsPresentation(book.Review, []);
        var browser = new ResultBrowser();
        browser.Navigate("recap", false, 4, 1);
        var row = Assert.Single(model.Render(browser, "a").Rows);
        Assert.Contains("罕见事件", row.Body);
        Assert.Contains("未公开事件", row.Body);
        Assert.DoesNotContain("普通", row.Body);
        Assert.Equal("F32", row.Icon);
        book.Submit(Round(2, first, new("new", "d", "同级新事件", 4)), _ => []);
        Assert.Equal("new", book.Featured!.Key);
        book.Submit(Round(3), _ => []);
        Assert.Null(book.Featured);
        book.Submit(Round(4, first, other), _ => []);
        Assert.Equal(first, book.Featured);
    }

    [Fact]
    public void Public_slots_are_distinct_bounded_and_never_erase_tied_or_hidden_awards()
    {
        var book = new MatchBook();
        book.Start("chaos");
        var offers = new List<HonorOffer>
        {
            Honor(1, "a", 7), Honor(1, "a", 7), Honor(1, "b", 7), Honor(1, "c", 2),
            Honor(3, "a", 5), Honor(4, "a", 8), Honor(6, "bot:2", 70),
            Honor(9, "c", 3, 2), Honor(11, "d", 4, 2), Honor(14, "d", 2, 2), Honor(16, "b", 4, 3),
            Honor(30, "a", 1, 4, true), Honor(30, "c", 2, 4, true)
        };
        book.Submit(Round(1), _ => offers);
        var result = book.Review!;
        Assert.Equal(6, result.Public.Count);
        Assert.Equal(6, result.Public.Select(s => s.Number).Distinct().Count());
        Assert.All(result.Public.SelectMany(s => s.Winners).GroupBy(w => w.Actor), group => Assert.InRange(group.Count(), 1, 2));
        Assert.Equal(4, result.Earned.Count(o => o.Actor == "a"));
        Assert.Equal(["a", "b"], result.Earned.Where(o => o.Number == 1).Select(o => o.Actor));
        Assert.DoesNotContain(result.Earned, o => o.Number == 6);
        Assert.Equal(2, Assert.Single(result.Public, s => s.Number == 30).Winners.Count);
        var page = new ResultBrowser();
        page.Navigate("personal", false, 4, 6);
        var model = new ResultsPresentation(result, []);
        Assert.Equal(4, model.Render(page, "a").Rows.Count);
        Assert.Empty(model.Render(page, "spectator").Rows);
        book.Submit(Round(2), _ => []);
        Assert.Empty(book.Review!.Public);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Native_panel_owns_both_orders_and_new_round_never_reopens_an_old_window(bool first)
    {
        var book = new MatchBook();
        book.Start("chaos");
        book.Submit(Round(1), _ => []);
        var window = new ResultsWindow();
        if (first) window.NativeOpening();
        window.Show(book.Review!, true, 40, 7);
        Assert.False(window.Visible(40));
        Assert.Equal(!first, window.Visible(41));
        window.NativeOpening();
        Assert.False(window.Visible(42));
        window.Show(book.Review!, true, 42, 7);
        Assert.False(window.Visible(44));
        window.StartRound();
        Assert.False(window.Visible(45));
        window.Show(book.Review!, false, 50, 1);
        Assert.True(window.Visible(50.2f));
        Assert.False(window.Visible(50.9f));
    }

    [Fact]
    public void Wallet_merges_only_actual_rewards_and_stops_at_the_round_boundary()
    {
        var pulse = new WalletPulse();
        Assert.Empty(pulse.Update(new(3, 5, 0, 4), 0));
        Assert.Equal("+2", pulse.Update(new(3, 7, 2, 4), .1f));
        Assert.Equal("+3", pulse.Update(new(3, 8, 3, 4), .2f));
        Assert.Equal("+4   表现奖励已满", pulse.Update(new(3, 9, 4, 4), .3f));
        Assert.Empty(pulse.Update(new(3, 9, 4, 4), 1));
        Assert.Equal(3, pulse.Revision);
        Assert.Empty(pulse.Update(new(4, 13, 0, 4), 1.1f));
        Assert.Equal("+1", pulse.Update(new(4, 14, 1, 4), 1.2f));
    }

    [Fact]
    public void Twenty_four_rounds_switch_sides_and_replay_the_same_final_build_without_issuing_tickets()
    {
        var match = new RandomMatch(shuffle: _ => { }, roll: () => 0);
        var book = new MatchBook(new Random(29));
        book.Start("random");
        match.Start();
        int predicted = 0;
        for (int n = 1; n <= 24; n++)
        {
            var team = n <= 12 ? 2 : 3;
            match.ObservePlayer(new("a", "甲", team));
            match.ObservePlayer(new("b", "乙", 5 - team));
            Assert.True(match.BeginRound(n, ["a", "b"]));
            var page = match.View("a", true)!;
            if (n == 1) Assert.True(match.Purchase("a", page.Offers[0].Key, page.Revision, true).Success);
            else Assert.Equal(predicted, page.Coupons);
            Assert.Null(match.Wallet("a"));
            Assert.True(match.EndFreeze());
            var hit = new RoundEventId(match.RoundId, RoundEventKind.Damage, 1);
            Assert.True(match.RecordCombat(hit, "a", "b", 140));
            Assert.False(match.RecordCombat(hit, "a", "b", 140));
            match.Combat("a", "honorDamage", 140);
            match.AwardPerformance("a", RandomPerformanceEvent.Kill, "k");
            Assert.Equal(2, match.Wallet("a")!.Value.Performance);
            Assert.True(match.EndRound(n, n <= 14 ? team : 5 - team));
            var report = match.LastReport!;
            Assert.True(book.Submit(report, _ => match.HonorCandidates()));
            Assert.False(book.Submit(report, _ => match.HonorCandidates()));
            Assert.Equal(n == 24, ResultsWindow.IsFinal(book.Review!, n, 24, 0, false, false));
            var ticket = report.Players.Single(p => p.Id == "a").Tickets!;
            predicted = ticket.Balance + ticket.BaseNext;
            if (n == 24)
            {
                Assert.Empty(ticket.Reminder);
                Assert.Equal(0, ticket.BaseNext);
                Assert.DoesNotContain("下轮", ResultsPresentation.Balance(ticket, true));
            }
        }
        Assert.Equal((14, 10), (book.Score(2), book.Score(3)));
        Assert.Equal(48, match.Statements().Count);
        Assert.All(match.Statements(), entry => Assert.True(entry.Balanced));
        var result = new ResultsPresentation(book.Review!, []);
        match.Stop();
        Assert.Equal(3360, result.Players.Single(p => p.Id == "a").Damage);
        Assert.Contains(result.Match.Earned, award => award.Number == 1 && award.Actor == "a");
        var nav = new ResultBrowser();
        nav.Navigate("build", true, 2, 0);
        Assert.Single(result.Render(nav, "a").Rows);
        nav.Navigate("nextPlayer", true, 2, 1);
        Assert.Empty(result.Render(nav, "a").Rows);
        nav.Navigate("recap", true, 2, 0);
        for (int i = 0; i < 6; i++) nav.Navigate("next", true, 2, 24);
        Assert.Equal(3, nav.Page);
        Assert.Equal(24, result.Render(nav, "a").Rows.Count);
    }

    [Fact]
    public void Every_roulette_game_has_three_native_cues_and_carnival_stats_cannot_cross_into_live()
    {
        Assert.Equal(42, ChaosBroadcast.Games.Length);
        Assert.Equal(20, ChaosBroadcast.Totals.Length);
        Assert.Equal(15, ChaosBroadcast.Common.Length);
        foreach (var (rules, i) in ChaosBroadcast.Games.Select((g, i) => (g, i)))
        {
            Assert.Equal(3, rules.Select(r => r.Stat).Distinct().Count());
            var round = new ChaosEvidence(i + 1, "bomb", []);
            var line = round.Get("a", "甲", 2);
            Assert.Empty(ChaosBroadcast.Build(round, 2));
            foreach (var cue in rules) line[cue.Stat] = cue.At;
            line.Kills = line.Assists = line.Net = line.Damage = line.Deaths = line.CarnivalKills = 999;
            var moments = ChaosBroadcast.Build(round, 2).Where(m => m.Key.StartsWith($"F{i + 1:00}.")).ToArray();
            Assert.Equal(3, moments.Length);
        }
        var separate = new ChaosEvidence(3, "bomb", []);
        var player = separate.Get("a", "甲", 2);
        player.CarnivalKills = 11;
        player.Add("carnival.red", 4);
        Assert.All(ChaosBroadcast.Build(separate, 2), m => Assert.True(m.Carnival));
        Assert.Equal(0, player.Kills);
    }

    [Fact]
    public void Random_broadcast_uses_round_deltas_and_only_earned_events()
    {
        var match = new RandomMatch();
        match.Start();
        match.ObservePlayer(new("a", "甲", 2));
        match.BeginRound(1, ["a"]);
        match.EndFreeze();
        MatchLine[] players = [Player("a")];
        Assert.Empty(RandomMoments.Select(match, players, 2));
        foreach (var cue in RandomMoments.Rules) match.Tally("a", cue.Stat, cue.At);
        foreach (var (key, limit, _, _) in RandomMoments.Timed) match.Tally("a", key, limit);
        var events = RandomMoments.Select(match, players, 2).ToArray();
        Assert.InRange(events.Length, 50, 70);
        Assert.Equal(events.Length, events.Select(e => e.Key).Distinct().Count());
        match.EndRound(1, 2);
        match.BeginRound(2, ["a"]);
        Assert.Empty(RandomMoments.Select(match, players, 2));
    }

    [Fact]
    public void Regulation_and_overtime_switch_only_on_actual_half_boundaries()
    {
        Assert.False(ChaosAwards.SideChanged(11, 24, 6));
        Assert.True(ChaosAwards.SideChanged(12, 24, 6));
        Assert.True(ChaosAwards.SideChanged(24, 24, 6));
        Assert.False(ChaosAwards.SideChanged(27, 24, 6));
        Assert.False(ChaosAwards.SideChanged(30, 24, 6));
        Assert.True(ChaosAwards.SideChanged(33, 24, 6));
    }
}
