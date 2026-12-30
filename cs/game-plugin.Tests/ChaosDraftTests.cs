using System.Security.Cryptography;
using System.Text;
using CaotaiCup.Gamemodes.Chaos;
using Xunit;

namespace CaotaiCup.GamePlugin.Tests;

public sealed class ChaosDraftTests
{
    [Fact]
    public void Only_one_payout_and_play_start_per_formal_attempt()
    {
        var rotation = new ChaosRotation();
        Assert.False(rotation.TryOpenShop());
        Assert.False(rotation.TryStartPlay());
        foreach (var round in new[] { 1, 1, 2, 3 })
        {
            Assert.True(rotation.NewRound(round, 2, out _));
            Assert.False(rotation.NewRound(round, 2, out _));
            Assert.True(rotation.TryOpenShop());
            Assert.False(rotation.TryOpenShop());
            Assert.True(rotation.TryStartPlay());
            Assert.False(rotation.TryStartPlay());
            rotation.RoundEnded();
            Assert.False(rotation.TryStartPlay());
            Assert.False(rotation.TryOpenShop());
        }
        rotation.Reset();
        Assert.False(rotation.TryOpenShop());
    }

    [Fact]
    public void Changing_map_and_team_constraints_never_retains_an_illegal_random_group()
    {
        var rng = new Random(21029);
        var draft = new ChaosDraft(new(), rng);
        bool Flip() => rng.Next(2) == 0;
        for (int i = 0; i < 256; i++)
        {
            var conditions = new DrawConditions(Flip(), Flip(), Flip(), Flip(), false,
                Flip(), Flip(), Flip(), Flip(), Flip(), Flip());
            var pick = Assert.IsType<ChaosSelection>(draft.Next(conditions));
            Assert.True(conditions.Accept(pick.Game));
            Assert.Equal(pick.Actual, Rules.Band(pick.Game, pick.Items, conditions.Space,
                conditions.Shop, conditions.FriendlyFire));
            Assert.NotNull(draft.Exact(pick.Game.Id, pick.Items, conditions));
            draft.Commit(pick, 3, conditions);
        }
    }

    private static readonly DrawConditions Ready = new(true, true, true, true, true, true, true, true, true);
    private static readonly ChaosRules Rules = ChaosRules.Current;

    [Fact]
    public void Manual_cycle_control_interrupts_M11_until_the_next_group_but_not_M12()
    {
        var manual = new HashSet<string>();
        ModifierRound Round(string id)
        {
            var pick = new ChaosSelection(Rules.Games.First(g => g.Id == "F01"), [id], 1, 1, 3);
            var context = new ChaosContext(pick, new(), [], null, manual);
            return new ModifierRound(pick.Number, context, new HashSet<string> { id });
        }

        var cycle = Round("M11");
        manual.Add("head");
        Assert.Equal(ModifierRules.Body(1), cycle.BodyScaleAt(1));
        manual.Add("bodycycle");
        cycle.ReleaseBodyCycle();
        cycle.ReleaseBodyCycle();
        Assert.Null(cycle.BodyScaleAt(2));
        Assert.Null(Round("M11").BodyScaleAt(3));
        Assert.Equal(.7f, Round("M12").BodyScaleAt(3));
        manual.Clear();
        Assert.Equal(ModifierRules.Body(4), Round("M11").BodyScaleAt(4));
    }

    [Fact]
    public void Runtime_index_matches_every_approved_combination_and_routes_all_modifiers()
    {
        var index = ChaosCombinations.Shared.Value;
        var draft = new ChaosDraft(new(), new Random(29));
        var reached = new HashSet<string>();
        var rows = new List<string>();
        foreach (var game in Rules.Games)
        {
            foreach (var option in index.For(game.Id))
            {
                var ids = game.Allow.Where(id => index.Contains(option.Mask, id)).ToArray();
                rows.Add($"{game.Id}:{string.Join(',', ids)}:{option.Band}\n");
                if (ids.Length == 0 || ids.All(reached.Contains)) continue;
                var pick = Assert.IsType<ChaosSelection>(draft.Exact(game.Id, ids, Ready));
                var context = new ChaosContext(pick, new(), [], null, new HashSet<string>());
                var modules = ChaosPlugin.Modules(pick, context, ids.ToHashSet());
                Assert.Single(modules.OfType<ModifierRound>());
                reached.UnionWith(ids);
            }
        }
        Assert.Equal(56, reached.Count);
        Assert.Equal(157132, rows.Count);
        rows.Sort(StringComparer.Ordinal);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(rows)));
        Assert.Equal("49c9c041a426296da884029aed7aa972ebd6f94e426e592b07996b3930c40a1b", Convert.ToHexStringLower(hash));
    }

    [Fact]
    public void Every_game_can_run_alone_and_titles_keep_their_approved_names()
    {
        foreach (var game in Rules.Games)
        {
            var draft = new ChaosDraft(new() { Games = [game.Id], Modifiers = [], Weights = [0, 0, 0, 0, 100] }, new Random(29));
            var pick = Assert.IsType<ChaosSelection>(draft.Next(Ready));
            Assert.Same(game, pick.Game);
            Assert.Empty(pick.Items);
            Assert.Equal((4, 0, 0), (pick.Requested, pick.Actual, pick.Total));
            Assert.Equal(game.Name, RevealCard.From(ChaosPlugin.Card(game)).Title);
            var context = new ChaosContext(pick, new(), [], null, new HashSet<string>());
            var modules = ChaosPlugin.Modules(pick, context, new HashSet<string>());
            if (pick.Number <= 16) Assert.Empty(modules);
            else
            {
                Assert.NotEmpty(modules);
                Assert.Equal(game.Win is "kills" or "points", modules.OfType<ArenaRound>().Any());
                if (pick.Number == 32) Assert.Single(modules.OfType<MovementRound>());
            }
            draft.Commit(pick, 1, Ready);
            Assert.Equal(game.Id, draft.Next(Ready)!.Game.Id);
        }
        foreach (var mod in Rules.Modifiers)
            Assert.Equal(mod.Name, RevealCard.From(ChaosPlugin.Card(mod)).Title);
    }

    [Fact]
    public void Reproducible_decks_finish_before_any_game_is_drawn_again()
    {
        static List<string> Play()
        {
            var draft = new ChaosDraft(new(), new Random(290));
            var replay = new List<string>();
            for (int cycle = 0; cycle < 2; cycle++)
            {
                var seen = new HashSet<string>();
                for (int i = 0; i < 42; i++)
                {
                    var pick = Assert.IsType<ChaosSelection>(draft.Next(Ready));
                    Assert.True(seen.Add(pick.Game.Id));
                    Assert.NotEqual(draft.Current?.Game.Id, pick.Game.Id);
                    Assert.InRange(pick.Items.Length, 0, 3);
                    Assert.Equal(pick.Actual, Rules.Band(pick.Game, pick.Items, true, true, true));
                    Assert.InRange(pick.Actual, 0, pick.Requested);
                    replay.Add($"{pick.Game.Id}:{pick.Label}:{string.Join(',', pick.Items)}");
                    draft.Commit(pick, 1, Ready);
                    if (draft.SwapNext) draft.Commit(draft.Next(Ready)!, 1, Ready);
                }
            }
            return replay;
        }
        Assert.Equal(Play(), Play());
    }

    [Fact]
    public void Downshift_uses_highest_feasible_band_then_avoids_reusing_modifiers()
    {
        var draft = new ChaosDraft(new() { Games = ["F32"], Modifiers = ["H01", "H05"] }, new Random(32));
        var pick = draft.Roll(Rules.Games[31], Ready, 4);
        Assert.Equal(Rules.Band(pick.Game, ["H01", "H05"], true, true, true), pick.Actual);
        Assert.Equal(2, pick.Items.Length);
        Assert.True(pick.Actual < pick.Requested);
        var all = new ChaosDraft(new(), new Random(32));
        var first = all.Roll(pick.Game, Ready, 1);
        all.Commit(first, 1, Ready);
        var second = all.Roll(pick.Game, Ready, 1);
        Assert.NotEmpty(first.Items);
        Assert.NotEmpty(second.Items);
        Assert.Empty(first.Items.Intersect(second.Items));
    }

    [Fact]
    public void Swapped_second_round_has_priority_and_invalid_request_never_replaces_the_queue()
    {
        var draft = new ChaosDraft(new(), new Random(32));
        Assert.True(draft.Schedule("F05", [], Ready));
        var first = draft.Next(Ready)!;
        draft.Commit(first, 5, Ready);
        Assert.True(draft.Schedule("F32", ["H01", "H05"], Ready));
        var queued = draft.Pending;
        Assert.False(draft.Schedule("F32", ["W07"], Ready));
        Assert.False(draft.Schedule("F32", ["H01", "H01"], Ready));
        Assert.Same(first, draft.Next(Ready with { CanSwap = false }));
        draft.Commit(first, 5, Ready);
        Assert.False(draft.SwapNext);
        Assert.Same(queued, draft.Pending);
        var ninja = draft.Next(Ready)!;
        Assert.Equal("F32", ninja.Game.Id);
        draft.Commit(ninja, 5, Ready);
        Assert.Same(ninja, draft.Next(Ready));
        Assert.True(draft.Schedule(ninja.Game.Id, ninja.Items, Ready));
        Assert.NotSame(ninja, draft.Next(Ready));
        draft.Cancel();
        Assert.Same(ninja, draft.Next(Ready));
        draft.Reset();
        Assert.Null(draft.Current);
        Assert.Null(draft.Pending);
        Assert.Equal(0, draft.RoundsLeft);
    }

    [Fact]
    public void One_shot_opening_is_only_claimed_after_validating_the_entire_itinerary()
    {
        var folder = Directory.CreateTempSubdirectory();
        var path = Path.Combine(folder.FullName, OpeningRound.FileName);
        var pool = new ChaosPool { Rules = Rules.Modifiers.Select(ChaosPlugin.Card).ToArray() };
        var draft = new ChaosDraft(new(), new Random(29));
        try
        {
            foreach (var bad in new[] { """[["F+1"]]""", """[["F32","W07"]]""", """[["F32","H05","H05"]]""" })
            {
                File.WriteAllText(path, bad);
                Assert.Throws<InvalidDataException>(() => OpeningRound.Take(folder.FullName, pool));
                Assert.True(File.Exists(path));
            }
            File.WriteAllText(path, """[["F32","H01","H05"],["F05"],["F39"]]""");
            Assert.Throws<InvalidOperationException>(() => OpeningRound.Take(folder.FullName, pool,
                playable: (item, _, _) => draft.Exact($"F{item.Festival:00}", item.Rules, Ready with { Bomb = false }) != null));
            Assert.True(File.Exists(path));
            var checkedRounds = new List<int>();
            var opening = OpeningRound.Take(folder.FullName, pool, playable: (item, round, showcase) =>
            {
                checkedRounds.Add(round);
                return !showcase && draft.Exact($"F{item.Festival:00}", item.Rules, Ready) != null;
            });
            Assert.Equal([1, 2, 4], checkedRounds);
            Assert.Equal([32, 5, 5, 39], opening.Select(item => item.Festival));
            Assert.Empty(OpeningRound.Take(folder.FullName, pool));
        }
        finally
        {
            foreach (var file in folder.GetFiles(OpeningRound.FileName + "*")) file.Delete();
            folder.Delete();
        }
    }

    [Fact]
    public void Restricted_pools_and_changed_conditions_fail_closed()
    {
        Assert.Throws<InvalidDataException>(() => new ChaosDraft(new() { Games = [] }, new Random()));
        Assert.Throws<InvalidDataException>(() => new ChaosDraft(new() { Games = ["F43"] }, new Random()));
        Assert.Throws<InvalidDataException>(() => new ChaosDraft(new() { Weights = [15, 25, 35, 20, 4] }, new Random()));
        var single = new ChaosDraft(new() { Games = ["F05"] }, new Random());
        Assert.Null(single.Next(Ready with { CanSwap = false }));
        Assert.Null(single.Next(Ready with { Bomb = false }));
        Assert.False(single.Schedule("F32", [], Ready));
        var draft = new ChaosDraft(new(), new Random(29));
        Assert.Null(draft.Exact("F07", [], Ready with { Ice = false }));
        Assert.Null(draft.Exact("F25", [], Ready with { Navigation = false }));
        Assert.Null(draft.Exact("F34", [], Ready with { Native = false }));
        Assert.Null(draft.Exact("F37", [], Ready with { Effects = false }));
        Assert.Null(draft.Exact("F23", [], Ready with { Effects = false }));
        Assert.Null(draft.Exact("F18", [], Ready with { Head = false }));
        Assert.Null(draft.Exact("F32", ["M10"], Ready with { Head = false }));
        Assert.Null(draft.Exact("F32", [], Ready with { Restrict = false }));
        foreach (var (requirement, ids) in Rules.Requires)
        foreach (var id in ids)
        {
            var game = Rules.Games.First(g => g.Allow.Contains(id));
            var env = Ready with { Space = requirement != "space", Shop = requirement != "shop",
                FriendlyFire = requirement != "friendlyFire" };
            Assert.True(draft.Schedule(game.Id, [id], Ready));
            Assert.Null(draft.Next(env));
            Assert.NotNull(draft.Pending);
            Assert.False(draft.Schedule(game.Id, [id], env));
            var limited = new ChaosDraft(new() { Games = [game.Id], Modifiers = [id] }, new Random(29));
            Assert.Empty(limited.Roll(game, env, 4).Items);
        }
    }
}
