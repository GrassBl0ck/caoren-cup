using CaorenCup.Contracts;

namespace CaorenCup.Gamemodes.Random;

public sealed partial class RandomMatch
{
    public static IReadOnlyDictionary<string, int> QualityWeights(int round) =>
        RandomCatalog.Economy.Weights.First(tier => Math.Clamp(round, 1, 24) <= tier.Through).Rates;

    public static int FreezeSeconds(int round) => RandomCatalog.Economy.FreezeDuration(round);

    private string[] NewOffers(Player player)
    {
        string? guarantee = null;
        if (Round == 1 && Settings.FirstRoundBlue) guarantee = "B";
        else if (player.GoldMisses >= Settings.GoldAfterMisses) guarantee = "S";

        var locked = player.Locked;
        var samples = new List<DrawSample>(3);
        var fresh = Draw(Eligible(player).Where(card => card.Key != locked), locked.Length == 0 ? 3 : 2,
            guarantee: guarantee, samples: samples);
        ObserveDraws(player, samples, manual: false);
        if (fresh.Any(key => Card(key).Quality == "S")) player.GoldMisses = 0;
        else if (fresh.Length > 0) player.GoldMisses = Math.Min(Settings.GoldAfterMisses, player.GoldMisses + 1);

        player.LastPage = [];
        if (locked.Length == 0) return fresh;
        int slot = Math.Clamp(Array.IndexOf(player.Offers, locked), 0, fresh.Length);
        var result = fresh.ToList();
        result.Insert(slot, locked);
        return result.ToArray();
    }

    private string[] Draw(IEnumerable<BuffDefinition> candidates, int count, string[]? avoid = null,
        string? guarantee = null, List<DrawSample>? samples = null)
    {
        if (count <= 0) return [];
        var remaining = candidates.ToList();
        var result = new List<string>(count);
        var weights = QualityWeights(Round);
        while (remaining.Count > 0 && result.Count < count)
        {
            // The previous page is a soft exclusion. The caller excludes the current one entirely.
            var preferred = avoid is { Length: > 0 } ? remaining.Where(c => !avoid.Contains(c.Key)).ToList() : remaining;
            if (preferred.Count == 0) preferred = remaining;
            var groups = preferred.GroupBy(c => c.Quality)
                .Select(group => (Quality: group.Key, Cards: group.ToArray(), Weight: weights.GetValueOrDefault(group.Key)))
                .OrderByDescending(group => group.Weight).ToArray();
            var total = groups.Sum(group => group.Weight);
            var selected = groups[0];
            bool forced = guarantee != null && (result.Count == count - 1 || remaining.Count == 1) &&
                groups.Any(g => g.Quality == guarantee);
            if (forced)
                selected = groups.First(g => g.Quality == guarantee);
            else if (total > 0)
            {
                var ticket = Math.Clamp(_roll(), 0, Math.BitDecrement(1d)) * total;
                foreach (var group in groups)
                {
                    ticket -= group.Weight;
                    if (ticket >= 0) continue;
                    selected = group;
                    break;
                }
            }
            if (samples != null && total > 0)
                samples.Add(new(selected.Quality, groups.Where(g => g.Quality == "S").Sum(g => g.Weight), total, forced));
            if (selected.Quality == guarantee) guarantee = null;
            var key = PickWithinQuality(selected.Cards);
            result.Add(key);
            remaining.RemoveAll(card => card.Key == key);
        }
        return result.ToArray();
    }

    private readonly record struct DrawSample(string Quality, int Gold, int Total, bool Forced);

    private void ObserveDraws(Player player, IReadOnlyList<DrawSample> samples, bool manual)
    {
        // Only the initial hand and successful manual refreshes are samples.
        // Purchases, undo replay, locked slots and forced quality picks never reroll luck.
        if (manual && samples.Count == 3 && samples.All(s => s is { Quality: "S", Forced: false }))
            Tally(player.Id, "tripleGold");
        foreach (var sample in samples)
        {
            if (sample.Forced)
            {
                if (sample.Quality == "S") Tally(player.Id, "goldGuarantee");
                continue;
            }
            if (sample.Quality == "S") Tally(player.Id, "goldDraw");
            if (sample.Gold <= 0 || sample.Gold >= sample.Total) continue;
            double chance = (double)sample.Gold / sample.Total;
            player.Draws.Add((chance, sample.Quality == "S"));
        }
    }

    private int OfferPrice(Player player, BuffDefinition card, bool directed = false)
    {
        if (Level(player, card) == 0) return card.Cost;
        var prices = directed ? Settings.DirectedUpgrade : Settings.NaturalUpgrade;
        return prices.GetValueOrDefault(card.Quality, card.Cost);
    }

    private bool CanDirect(Player player, BuffDefinition card) =>
        Level(player, card) > 0 && !player.PurchasedCards.Contains(card.Key) &&
        !player.Sold.Contains(card.Key) && CanImprove(player, card);

    public GameModeResult DirectedUpgrade(string id, string key, long revision, bool freeze)
    {
        lock (_gate)
        {
            if (!CanTrade(freeze) || !Settings.IsDirected(Round))
                return GameModeResult.Fail("只能在定向升级回合的冻结期间使用。");
            var player = Get(id);
            if (revision != player.Revision) return Stale();
            if (!CanDraft(player, freeze) || player.DirectedUsed)
                return GameModeResult.Fail("本回合没有剩余的定向升级机会。");
            if (LevelCard(key) is not { } card || !CanDirect(player, card))
                return GameModeResult.Fail("这张牌不能定向升级。");
            if (!CanPay(player, OfferPrice(player, card, directed: true)))
                return GameModeResult.Fail("强化券不足。");
            return CommitPurchase(player, card, Level(player, card) + 1, directed: true);
        }
    }
}
