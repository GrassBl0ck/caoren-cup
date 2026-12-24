using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CaorenCup.Contracts;
using CaorenCup.Gamemodes.Chaos;
using CaorenCup.Gamemodes.Random;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class EntertainmentRulesTests
{
    [Fact]
    public void Catalog_keys_levels_prices_and_retirements_are_shared_by_draft_and_admin()
    {
        using var file = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "catalog-source.json")));
        var source = file.RootElement;
        var match = new RandomMatch();
        match.Start();
        match.ObservePlayer(new("p", "玩家", 2));
        match.BeginRound(1, ["p"]);
        var admin = match.AdminSnapshot([]).Catalog;
        var enabled = source.GetProperty("enabled").EnumerateArray().ToArray();
        Assert.Equal(71, enabled.Length);
        Assert.Equal(71, admin.Count);
        foreach (var row in enabled)
        {
            var id = row.GetProperty("displayId").GetString()!;
            var card = Assert.Single(admin, c => c.DisplayId == id);
            Assert.Equal(row.GetProperty("key").GetString(), card.Key);
            Assert.Equal(row.GetProperty("name").GetString(), card.Name);
            Assert.Equal(row.GetProperty("active").GetBoolean(), card.Active);
            Assert.Equal(row.GetProperty("maxLevel").GetInt32(), card.MaxLevel);
            Assert.Equal(row.GetProperty("scope").GetString(), card.Scope);
            Assert.Equal(source.GetProperty("economy").GetProperty("price").GetProperty(card.Quality).GetInt32(), card.Cost);
            Assert.Same(RandomCatalog.Find(id), RandomCatalog.Find(card.Key));
        }
        Assert.Equal(26, source.GetProperty("retired").GetArrayLength());
        foreach (var row in source.GetProperty("retired").EnumerateArray())
        {
            var key = row.GetProperty("key").GetString()!;
            Assert.Null(RandomCatalog.Find(row.GetProperty("displayId").GetString()!));
            Assert.Null(RandomCatalog.Find(key));
            Assert.False(match.DebugChange(new("give", "p", key)).Success);
        }
        foreach (var relation in source.GetProperty("relations").EnumerateArray())
            foreach (var id in relation.GetProperty("cards").EnumerateArray())
                Assert.NotNull(RandomCatalog.Find(id.GetString()!));
        Assert.All(match.View("p", true)!.Offers, offer => Assert.Contains(admin, card => card.Key == offer.Key));
        Assert.Null(RandomCatalog.Find("穿火靴"));
        Assert.False(RandomCatalog.Find("火箭靴")!.Active);
        Assert.Equal(1, RandomCatalog.Find("听声辨位")!.MaxLevel);
        Assert.Equal(1, RandomCatalog.Find("搏命超载")!.MaxLevel);
        Assert.Equal("团队", RandomCatalog.Find("全队雷达扫描")!.Scope);
    }

    [Fact]
    public void Every_rule_is_reachable_and_the_reviewed_combinations_are_preserved()
    {
        var rules = ChaosRules.Current;
        Assert.Equal(Enumerable.Range(1, 42).Select(i => $"F{i:00}"), rules.Games.Select(g => g.Id));
        var effects = rules.SupportedEffects(ChaosPool.Read(Path.Combine(AppContext.BaseDirectory, "chaos-pool.json")));
        Assert.Equal(56, rules.Modifiers.Length);
        Assert.Equal(56, effects.Rules.Count(r => r.Enabled));
        var reached = new HashSet<string>();
        var combinations = new List<string>();
        foreach (var game in rules.Games)
        {
            Assert.Equal(game.Id == "F05" ? 2 : 1, game.Rounds);
            Assert.Equal(0, rules.Band(game, [], true, true, true));
            var ids = new List<string>();
            void Visit(int start)
            {
                int band = rules.Band(game, ids, true, true, true);
                if (band >= 0)
                {
                    combinations.Add($"{game.Id}:{string.Join(',', ids)}:{band}\n");
                    reached.UnionWith(ids);
                }
                if (ids.Count == 3) return;
                for (int i = start; i < game.Allow.Length; i++)
                {
                    ids.Add(game.Allow[i]);
                    Visit(i + 1);
                    ids.RemoveAt(ids.Count - 1);
                }
            }
            Visit(0);
        }
        Assert.Equal(157132, combinations.Count);
        // Reference: approved 42-game draw simulator, all conditions enabled.
        combinations.Sort(StringComparer.Ordinal);
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(combinations)));
        Assert.Equal("49c9c041a426296da884029aed7aa972ebd6f94e426e592b07996b3930c40a1b", Convert.ToHexStringLower(digest));
        Assert.Equal(56, reached.Count);
        Assert.All(effects.Rules, effect => Assert.Contains(effect.Id, reached));
    }

    [Fact]
    public void Restrictions_are_enforced_even_for_a_specific_selection()
    {
        var rules = ChaosRules.Current;
        var ninja = rules.Games.Single(g => g.Id == "F32");
        Assert.True(rules.Band(ninja, ["H01", "H05"], true, true, true) > 0);
        Assert.Equal(-1, rules.Band(ninja, ["H05", "H05"], true, true, true));
        Assert.Equal(-1, rules.Band(ninja, ["W07"], true, true, true));
        var moon = rules.Games.Single(g => g.Id == "F17");
        Assert.Equal(-1, rules.Band(moon, ["H14", "M14"], true, true, true));
        foreach (var (requirement, ids) in rules.Requires)
        foreach (var id in ids)
        {
            var game = rules.Games.First(g => g.Allow.Contains(id));
            Assert.True(rules.Band(game, [id], true, true, true) > 0);
            Assert.Equal(-1, rules.Band(game, [id], requirement != "space", requirement != "shop", requirement != "friendlyFire"));
        }
        var challenge = rules.Games.First(g => g.Allow.Contains("W05") && g.Allow.Contains("M10"));
        Assert.Equal(-1, rules.Band(challenge, ["W05"], true, true, true));
        Assert.Equal(3, rules.Band(challenge, ["W05", "M10"], true, true, true));
    }

    [Fact]
    public void Replays_do_not_transfer_an_event_or_undo_the_same_purchase_twice()
    {
        var ledger = new RoundJournal();
        var matchId = Guid.NewGuid();
        ledger.Start(matchId.ToString("N"));
        ledger.Begin(1);
        Assert.Equal(matchId, ledger.Current.Match);
        var purchase = new RoundEventId(ledger.Current, RoundEventKind.Purchase, 1);
        Assert.True(ledger.TryRecord(purchase, new("a", 3, "extra_jump")));
        Assert.False(ledger.TryRecord(purchase, new("b", 8, "another")));
        Assert.False(ledger.TryUndo(purchase, "b", out _));
        Assert.True(ledger.TryUndo(purchase, "a", out var original));
        Assert.Equal(3, original.Amount);
        Assert.False(ledger.TryUndo(purchase, "a", out _));
        ledger.End();
        ledger.Begin(1);
        Assert.NotEqual(purchase.Round, ledger.Current);
        Assert.False(ledger.TryRecord(purchase, original));
        ledger.Stop();
        Assert.False(ledger.TryGet(purchase, out _));
    }

    [Fact]
    public void Only_a_successful_purchase_creates_a_trade_and_replays_cannot_charge_twice()
    {
        var card = RandomCatalog.Find("extra_jump")!;
        var match = new RandomMatch([card]);
        match.Start();
        match.BeginRound(1, ["p"]);
        var before = match.View("p", true)!;
        var id = new RoundEventId(match.RoundId, RoundEventKind.Purchase, before.Revision);
        Assert.False(match.Purchase("p", card.Key, before.Revision, false).Success);
        Assert.Null(match.Entry(id));
        Assert.True(match.Purchase("p", card.Key, before.Revision, true).Success);
        Assert.False(match.Purchase("p", card.Key, before.Revision, true).Success);
        Assert.Equal(new RoundEntry("p", 3, card.Key), match.Entry(id));
        Assert.Equal(1, match.View("p", true)!.Coupons);
        match.Stop();
        Assert.Null(match.Entry(id));
    }

    [Fact]
    public void Combat_replay_survives_reconnect_but_not_round_or_match_restart()
    {
        var match = new RandomMatch();
        match.Start();
        match.BeginRound(1, ["p"]);
        var hit = new RoundEventId(match.RoundId, RoundEventKind.Damage, 1);
        Assert.True(match.RecordCombat(hit, "p", "q", 25));
        match.ObservePlayer(new("p", "重连", 2));
        Assert.False(match.RecordCombat(hit, "p", "q", 25));
        Assert.True(match.RecordCombat(hit with { Sequence = 2 }, "p", "q", 25));
        var kill = hit with { Kind = RoundEventKind.Kill };
        Assert.True(match.RecordCombat(kill, "p", "q", 1));
        Assert.False(match.RecordCombat(kill, "x", "q", 1));
        match.EndRound(1);
        match.BeginRound(2, ["p"]);
        Assert.False(match.RecordCombat(hit, "p", "q", 25));
        match.Stop();
        match.Start();
        match.BeginRound(1, ["p"]);
        Assert.NotEqual(hit.Round.Match, match.RoundId.Match);
        Assert.False(match.RecordCombat(hit, "p", "q", 25));
    }
}
