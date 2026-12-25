using CaorenCup.Contracts;

namespace CaorenCup.Gamemodes.Random;

public sealed partial class CaorenCupRandomPlugin
{
    RandomPlayerView? ICaorenCupRandomApi.CreateWarmupPreview() => RandomMatch.CreateWarmupPreview();
}

public sealed partial class RandomMatch
{
    private static RandomMatch PracticeRound(out string[] roster)
    {
        var random = new System.Random(291);
        var game = new RandomMatch(shuffle: cards => random.Shuffle(cards), roll: random.NextDouble, roundCoupons: 20);
        game.Start("00000000-0000-0000-0000-000000000291");
        roster = Enumerable.Range(0, 10).Select(index => $"warmup-{index}").ToArray();
        for (int i = 0; i < roster.Length; i++)
            game.ObservePlayer(new(roster[i], roster[i], i < 5 ? 2 : 3));
        game.BeginRound(1, roster);
        foreach (var player in roster)
        {
            var view = game.View(player, window: true)!;
            if (view.Offers.Count > 0) game.Purchase(player, view.Offers[0].Key, view.Revision, window: true);
        }
        return game;
    }

    internal static void RehearseStore()
    {
        var game = PracticeRound(out var players);
        var view = game.View(players[0], window: true)!;
        game.Reroll(players[0], view.Revision, window: true);
        game.AdminSnapshot([]);
    }

    // The damage hooks also use closed value-type dictionaries. Preparing the
    // caller alone does not JIT their first insert, lookup and removal.
    internal static void RehearseDamageLedger()
    {
        var damage = new Dictionary<(uint, nint), (int, int, RoundEventId)>();
        var origin = new RoundEventId(default, RoundEventKind.Damage, 1);
        damage[(1, 2)] = (100, 50, origin);
        damage.Remove((1, 2), out _);
        var insurance = new Dictionary<nint, BuffReservation> { [1] = default };
        insurance.Remove(1, out _);
        var legacy = new Dictionary<string, LegacyBonus>(StringComparer.Ordinal) { ["preview"] = default };
        legacy.TryGetValue("preview", out _);
        var boosts = new Dictionary<uint, OverdriveWindow> { [1] = OverdriveWindow.Start(0) };
        boosts.TryGetValue(1, out _);
    }

    internal static void RehearseRound()
    {
        var game = PracticeRound(out var players);
        game.EndFreeze();
        game.RecordCombat(new(game.RoundId, RoundEventKind.Damage, 1), players[0], players[5], 80);
        game.RecordCombat(new(game.RoundId, RoundEventKind.Kill, 2), players[0], players[5], 1);
        game.AwardPerformance(players[0], RandomPerformanceEvent.Kill, "warmup");
        game.EndRound(1, 2);
        if (game.LastReport is { } report)
        {
            var moments = RandomMoments.Select(game, report.Players, report.WinningTeam).ToArray();
            MatchBook.Preview(report with { Moments = moments }, _ => game.HonorCandidates());
        }
    }

    internal static RandomPlayerView CreateWarmupPreview()
    {
        const string player = "menu-warmup-preview";
        var rng = new System.Random(0);
        // Exercise the real draw and snapshot code, but never touch the running match or its RNG.
        var scratch = new RandomMatch(shuffle: cards => rng.Shuffle(cards), roll: rng.NextDouble);
        scratch.Start();
        scratch.ObservePlayer(new(player, player, 2));
        scratch.BeginRound(1, [player]);
        var snapshot = scratch.View(player, window: true)!;
        var active = RandomCatalog.Cards.First(card => card.Active && card.Scope == "个人").View(1);
        return snapshot with
        {
            Owned = [active, .. snapshot.Offers.Where(card => card.Key != active.Key).Take(1)],
            ActiveBindings = [new(1, active)],
            Skills = [new(active.Key, active.Name, false, "")]
        };
    }
}
