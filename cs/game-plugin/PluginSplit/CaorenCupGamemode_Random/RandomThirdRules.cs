namespace CaorenCup.Gamemodes.Random;

public sealed partial class RandomMatch
{
    private string? _sealedPlayer;
    private bool _oldEraSpent;

    public string? SetDuelDomain(string? first, string? second)
    {
        lock (_gate)
        {
            string? next = null;
            if (Running && RoundOpen && first is not null && second is not null && first != second &&
                _cards.FirstOrDefault(card => card.Key == RandomCatalog.DuelDomain) is { } domain)
            {
                var left = Get(first);
                var right = Get(second);
                var leftHasDomain = Level(left, domain) > 0;
                var rightHasDomain = Level(right, domain) > 0;
                if (leftHasDomain != rightHasDomain) next = leftHasDomain ? second : first;
            }
            if (_sealedPlayer == next) return null;
            _sealedPlayer = next;
            if (next is not null)
                foreach (var card in _cards.Where(card => card.Scope != "团队")) CancelCardTasks(next, card.Key);
            return next;
        }
    }

    public bool IsSealed(string id)
    {
        lock (_gate) return _sealedPlayer == id;
    }

    private void ConsumeOldEra()
    {
        _oldEraSpent = true;
        foreach (var player in _players.Values)
        {
            if (player.CopyTarget == RandomCatalog.OldEra)
            {
                player.CopyTarget = null;
                player.CopyTargetRound = 0;
            }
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
    public const int DuelHealth = 100;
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
    public static float ArmyReduction(int allies) => Math.Clamp(allies, 0, 5) * 0.05f;
    public static double GlassHealth(int stacks) => Math.Pow(0.95, Math.Max(0, stacks));
    public static float GlassDamage(int stacks) => MathF.Pow(1.025f, Math.Max(0, stacks));
    public static float OldEraDamage(int targetMaximum, bool heavy) => targetMaximum * (heavy ? 0.40f : 0.25f);
    public static int PearlHealth(int health) => Math.Max(1, health - health / 4);
}
