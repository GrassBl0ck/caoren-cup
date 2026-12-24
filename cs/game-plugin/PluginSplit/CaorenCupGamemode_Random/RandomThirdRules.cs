namespace CaorenCup.Gamemodes.Random;

public sealed partial class RandomMatch
{
    private bool _oldEraSpent;

    private void ConsumeOldEra()
    {
        _oldEraSpent = true;
        foreach (var player in _players.Values)
        {
            ReconcileOffers(player);
            player.Revision = ++_revision;
        }
    }

    private string PickWithinQuality(BuffDefinition[] cards)
    {
        if (cards.All(card => card.DrawWeight == 1))
        {
            var keys = cards.Select(card => card.Key).ToArray();
            _shuffle(keys);
            return keys[0];
        }
        return RandomThirdRules.WeightedCard(cards, _roll()).Key;
    }
}

public static class RandomThirdRules
{
    public const int NormalHealthCap = 500;
    public const int OldEraHealth = 1_500;
    public const int HalfLifeHealth = 32_768;

    public static BuffDefinition WeightedCard(IReadOnlyList<BuffDefinition> cards, double roll)
    {
        var ticket = Math.Clamp(roll, 0, Math.BitDecrement(1d)) * cards.Sum(card => card.DrawWeight);
        foreach (var card in cards)
        {
            ticket -= card.DrawWeight;
            if (ticket < 0) return card;
        }
        return cards[^1];
    }

    public static int HalveUp(int amount) => amount / 2 + amount % 2;
    public static float ArmyReduction(int allies, int level = 1) =>
        Math.Min(0.75f, Math.Max(0, allies) * RandomReferenceRules.Tier(level, 10, 15, 20) / 100f);
    public static float OldEraDamage(int targetMaximum, bool heavy) => targetMaximum * (heavy ? 0.40f : 0.25f);
    public static int PearlHealth(int health) => Math.Max(1, health - health / 4);
}
