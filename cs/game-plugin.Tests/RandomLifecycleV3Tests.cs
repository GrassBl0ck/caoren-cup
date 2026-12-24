using CaorenCup.Contracts;
using CaorenCup.Gamemodes.Random;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

// Exercises the managed boundaries. Native callbacks and real controllers are not simulated.
public sealed class RandomLifecycleV3Tests
{
    private const string Owner = "76561198000000001";
    private const string Wing = "76561198000000002";
    private const string Rival = "76561198000000003";
    private const string Radar = "combat_insight";
    private const string Chicken = "chicken_growth";
    private const string Jump = "extra_jump";

    private sealed class Session
    {
        internal readonly RandomMatch Match = new(shuffle: _ => { }, roll: () => 0);
        internal readonly MatchBook Book = new(new System.Random(7));
        private readonly RandomGameModeProvider _provider;
        private readonly GameModeRuntimeContext _context = new()
        {
            ExecuteServerCommand = _ => { }, Notify = _ => { }, GetCurrentMap = () => "de_test"
        };

        internal Session()
        {
            _provider = new(() => GameModeResult.Ok("ok"), Live, Stop);
        }

        private void Live()
        {
            Book.Start("random");
            Match.Start(Book.Match.ToString(), _provider.Configuration);
            if (_provider.Configuration.Custom) Book.MarkCustom();
        }

        private void Stop()
        {
            Book.Stop();
            Match.Stop();
        }

        internal void Open(Dictionary<string, string> values)
        {
            Assert.True(GameModeCvarValidator.Validate(_provider.Descriptor, values, true).Success);
            Assert.True(_provider.ValidateOverrides(values).Success);
            Assert.True(_provider.ValidateStart(new("random", "de_test", 20, values), _context).Success);
            Assert.True(_provider.OnWarmupStarted(_context).Success);
            Assert.False(Match.Running);
            Assert.True(_provider.OnLiveStarted(_context).Success);
        }

        internal void Close()
        {
            Assert.True(_provider.OnStopped(_context).Success);
            Assert.Null(Book.Review);
            Assert.False(Match.Running);
            Assert.Null(Match.LastReport);
            Assert.Empty(Match.Statements());
            Assert.Empty(Match.HonorCandidates());
            Assert.Empty(Match.AdminSnapshot([]).Players);
        }

        internal MatchReview Finish(int number, int winner)
        {
            Assert.True(Match.EndRound(number, winner));
            var report = Match.LastReport!;
            var moments = RandomMoments.Select(Match, report.Players, report.WinningTeam).ToArray();
            Assert.True(Book.Submit(report with { Moments = moments }, _ => Match.HonorCandidates()));
            Assert.False(Match.EndRound(number, winner));
            Assert.False(Book.Submit(report, _ => throw new InvalidOperationException()));
            return Book.Review!;
        }
    }

    [Fact]
    public void Custom_season_keeps_one_ledger_through_switch_and_reconnect_then_reopens_standard()
    {
        var session = new Session();
        session.Open(new()
        {
            ["css_random_income"] = "20", ["css_random_cap"] = "1", ["css_random_buys"] = "4",
            ["css_random_free"] = "0", ["css_random_exchanges"] = "2", ["css_random_upgrade"] = "2",
            ["css_random_freeze"] = "16", ["css_random_extra"] = "14",
            ["css_random_cards"] = "extra_jump.nuke.chicken_growth.tank_engine.quick_dash.combat_insight"
        });
        var match = session.Match;
        RandomPlayerView Page() => match.View(Owner, true)!;
        int balance = 0;
        long oldRevision = 0;
        RoundEventId openingDamage = default;
        for (int round = 1; round <= 24; round++)
        {
            int side = round <= 12 ? 2 : 3;
            bool absent = round is 12 or 13;
            match.ObservePlayer(new(Owner, "队长", side));
            match.ObservePlayer(new(Rival, "对手", 5 - side));
            if (!absent) match.ObservePlayer(new(Wing, round >= 14 ? "回归队友" : "队友", side));
            string[] participants = absent ? [Owner, Rival] : [Owner, Wing, Rival];
            Assert.True(match.BeginRound(round, participants));
            if (round == 13) match.ObservePlayer(new(Wing, "旁观中", 1));
            Assert.Equal(round % 2 == 0 ? 30 : 16, match.Settings.FreezeDuration(round));
            balance += 20;
            Assert.Equal(balance, Page().Coupons);
            if (round == 1)
            {
                oldRevision = Page().Revision;
                Assert.False(match.Exchange(Owner, oldRevision, true, _ => false).Success);
                int debited = 0;
                bool Debit(int amount) { debited += amount; return true; }
                Assert.True(match.Exchange(Owner, oldRevision, true, Debit).Success);
                Assert.False(match.Exchange(Owner, oldRevision, true, Debit).Success);
                Assert.Equal(500, debited);
                var revision = Page().Revision;
                Assert.True(match.Purchase(Owner, Jump, revision, true).Success);
                match.ObservePlayer(new(Owner, "队长重连", side));
                Assert.False(match.Purchase(Owner, Jump, revision, true).Success);
                balance += 1 - 3;
            }
            if (round == 2)
            {
                Assert.True(match.DirectedUpgrade(Owner, Jump, Page().Revision, true).Success);
                balance -= 3;
            }
            if (round == 3)
            {
                Assert.True(match.Distribute(new("coupons", "@all", "", 5, round), participants, out var changed).Success);
                Assert.Equal(participants, changed);
                Assert.True(match.DebugChange(new("give", Owner, Radar)).Success);
                Assert.True(match.ScheduleCardBan("nuke").Success);
                session.Book.MarkIntervention();
                balance += 5;
            }
            if (round >= 4) Assert.DoesNotContain(Page().Offers, card => card.Key == "nuke");
            if (round == 14)
            {
                Assert.Equal(1, match.Level(Wing, Radar));
                Assert.Equal(0, match.Level(Rival, Radar));
                Assert.Equal(12 * 20 + 5, match.View(Wing, true)!.Coupons);
            }
            Assert.True(match.EndFreeze());
            Assert.Null(match.Wallet("unknown"));
            if (absent)
            {
                Assert.Null(match.Wallet(Wing));
                Assert.Null(match.HudView(Wing));
            }
            if (round == 14)
            {
                Assert.Equal(Wing, match.TransferRadar(Owner, [Rival, Wing]));
                Assert.True(match.TryUse(Wing, Radar, 1, 0, 1));
                match.ObservePlayer(new(Wing, "回归队友", side));
                Assert.False(match.TryUse(Wing, Radar, 1, 0, 2));
            }
            if (round == 15) Assert.True(match.TryUse(Owner, Radar, 1, 0, 1));
            var hit = new RoundEventId(match.RoundId, RoundEventKind.Damage, 1);
            if (round == 1) openingDamage = hit;
            else Assert.False(match.RecordCombat(openingDamage, Owner, Rival, 150));
            Assert.True(match.RecordCombat(hit, Owner, Rival, 150));
            Assert.False(match.RecordCombat(hit, Owner, Rival, 150));
            match.Combat(Owner, "honorDamage", 150);
            match.Combat(Owner, "triggers", card: Jump);
            Assert.True(match.RecordCombat(hit with { Kind = RoundEventKind.Kill }, Owner, Rival, 1));
            Assert.Equal(1, match.AwardPerformance(Owner, RandomPerformanceEvent.Kill, "kill:1").Awarded);
            Assert.Equal(0, match.AwardPerformance(Owner, RandomPerformanceEvent.Kill, "kill:1").Awarded);
            balance++;
            Assert.Equal(new TicketBalance(round, balance, 1, 1), match.Wallet(Owner)!.Value);
            var review = session.Finish(round, round % 3 == 0 ? 5 - side : side);
            Assert.Equal(round < 3 ? EntertainmentKind.Custom : EntertainmentKind.Intervention, review.Kind);
            var players = review.Latest.Report.Players;
            Assert.Equal(participants.Length, players.Count);
            var line = Assert.Single(players, p => p.Id == Owner);
            Assert.Equal(2, line.Team);
            Assert.Equal(150, line.Damage);
            Assert.Equal(balance, line.Tickets!.Balance);
            Assert.Equal(round < 24 ? 20 : 0, line.Tickets.BaseNext);
            if (round == 14) Assert.Contains(players, player => player.Id == Wing && player.Name == "回归队友");
        }

        var final = session.Book.Review!;
        Assert.Equal((16, 8), (final.TeamA, final.TeamB));
        Assert.Equal(24, final.Rounds.Count);
        Assert.Contains(final.Earned, e => e.Actor == Owner && e.Number == 1 && e.Value == 3600);
        Assert.Contains(final.Earned, e => e.Actor == Owner && e.Number == 2 && e.Value == 24);
        Assert.Contains(final.Latest.Report.Players.Single(p => p.Id == Owner).Cards,
            c => c.Key == Jump && c.Level == 2 && c.Contribution.Contains("触发 24 次"));
        var statements = match.Statements();
        Assert.Equal(72, statements.Count);
        Assert.All(statements, row => Assert.True(row.Balanced));
        Assert.Equal(22 * 20, statements.Where(row => row.PlayerId == Wing).Sum(row => row.Base));
        Assert.Equal(504, statements.Last(row => row.PlayerId == Owner).Closing);

        session.Close();
        session.Open(new());
        Assert.NotEqual(final.Match, session.Book.Match);
        Assert.Equal(EntertainmentKind.Standard, session.Book.Kind);
        match.ObservePlayer(new(Owner, "新对局", 2));
        match.BeginRound(1, [Owner]);
        Assert.Equal(71, match.AdminSnapshot([]).Catalog.Count);
        Assert.Equal(4, Page().Coupons);
        Assert.Empty(Page().Owned);
        Assert.False(match.Purchase(Owner, Jump, oldRevision, true).Success);
        Assert.Empty(match.Contribution(Owner, Jump).Text);
        match.EndFreeze();
        Assert.False(match.RecordCombat(openingDamage, Owner, Rival, 150));
        var standard = session.Finish(1, 3);
        Assert.Equal(0, Assert.Single(standard.Latest.Report.Players).Damage);
        Assert.Equal((0, 1), (standard.TeamA, standard.TeamB));
        Assert.Equal(24, final.Rounds.Count);
        session.Close();
    }

    [Fact]
    public void Interrupted_revival_and_next_round_ban_cannot_cross_another_custom_lobby()
    {
        var session = new Session();
        var match = session.Match;
        session.Open(new() { ["css_random_income"] = "6" });
        match.ObservePlayer(new(Owner, "队长", 2));
        match.BeginRound(1, [Owner]);
        Assert.True(match.DebugChange(new("give", Owner, ReferenceBuffs.Respawn)).Success);
        match.EndFreeze();
        Assert.True(match.TryReserve(Owner, ReferenceBuffs.Respawn, 1, 0, 1, out var pending));
        Assert.True(match.ScheduleCardBan(ReferenceBuffs.Respawn).Success);
        session.Close();
        session.Open(new() { ["css_random_upgrade"] = "0" });
        match.ObservePlayer(new(Owner, "队长", 2));
        match.BeginRound(1, [Owner]);
        Assert.Equal(4, match.View(Owner, true)!.Coupons);
        Assert.True(match.DebugChange(new("give", Owner, ReferenceBuffs.Respawn)).Success);
        match.EndFreeze();
        Assert.True(match.TryReserve(Owner, ReferenceBuffs.Respawn, 1, 0, 1, out var current));
        Assert.False(match.Complete(pending, () => throw new InvalidOperationException(), 2));
        Assert.True(match.Complete(current, () => true, 4));
        Assert.False(match.Complete(current, () => throw new InvalidOperationException(), 4));
        Assert.Equal(1, match.Usage(Owner, ReferenceBuffs.Respawn).Used);
        session.Close();
    }

    [Fact]
    public void Chicken_clock_accumulates_held_combat_time_across_sale_round_end_and_repurchase_only_once()
    {
        var session = new Session();
        session.Open(new() { ["css_random_cards"] = "extra_jump.nuke.chicken_growth" });
        var match = session.Match;
        match.ObservePlayer(new(Owner, "队长", 2));
        for (int round = 1; round <= 4; round++)
        {
            match.BeginRound(round, [Owner]);
            long revision = match.View(Owner, true)!.Revision;
            if (round is 1 or 3) Assert.True(match.Purchase(Owner, Chicken, revision, true).Success);
            if (round == 2) Assert.True(match.Sell(Owner, Chicken, revision, true).Success);
            match.AdvanceChickenClock(Owner, 30);
            match.EndFreeze();
            match.AdvanceChickenClock(Owner, round == 2 ? 80 : 2.5f);
            if (round != 2)
            {
                int layers = round == 1 ? 2 : 4;
                for (int i = 0; i < layers; i++)
                {
                    Assert.True(match.AddGrowth(Owner, Chicken));
                    match.RecordChickenLayer(Owner);
                }
            }
            if (round == 4)
            {
                match.AdvanceChickenClock(Owner, 1);
                match.RecordChickenLayer(Owner);
            }
            var review = session.Finish(round, 2);
            if (round < 4) Assert.DoesNotContain(review.Earned, offer => offer.Number == 35);
            else Assert.Equal(1d / 7500, Assert.Single(review.Earned, offer => offer.Number == 35).Value);
        }
        session.Close();
    }
}
