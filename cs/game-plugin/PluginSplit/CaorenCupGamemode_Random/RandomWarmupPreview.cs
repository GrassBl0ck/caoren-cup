using CaorenCup.Contracts;

namespace CaorenCup.Gamemodes.Random;

public sealed partial class CaorenCupRandomPlugin
{
    RandomPlayerView? ICaorenCupRandomApi.CreateWarmupPreview() => RandomMatch.CreateWarmupPreview();
}

public sealed partial class RandomMatch
{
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
