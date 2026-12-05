using CaorenCup.Contracts;

namespace CaorenCup.Gamemodes.Random;

public sealed partial class RandomMatch
{
    private bool CanImprove(Player player, BuffDefinition card)
    {
        if (BlackHoleUnavailable(player, card)) return false;
        if (card.Key == RandomCatalog.OldEra && _oldEraSpent) return false;
        if (card.Repeatable) return true;
        var level = Level(player, card);
        if (card.Key != RandomCatalog.GrenadeReserve) return level < card.MaxLevel;
        var nuke = player.Levels.GetValueOrDefault(RandomCatalog.Nuke);
        return RandomGrenadeCapacity.Get("weapon_flashbang", level, nuke) != RandomGrenadeCapacity.Get("weapon_flashbang", level + 1, nuke)
            || RandomGrenadeCapacity.Get("weapon_smokegrenade", level, nuke) != RandomGrenadeCapacity.Get("weapon_smokegrenade", level + 1, nuke);
    }

    private static int OfferCost(Player player, BuffDefinition card) =>
        player.CopyOffer == card.Key ? card.Cost / 2 : card.Cost;

    private static bool IsReservedOffer(Player player, string key) =>
        key == player.Locked || key == player.CopyOffer;

    private RandomBuffView OfferView(Player player, BuffDefinition card) =>
        card.View(Level(player, card) + 1) with { Cost = OfferCost(player, card), IsCopy = player.CopyOffer == card.Key };

    public RandomBuffView? TryCopyFromKill(string attacker, string victim)
    {
        lock (_gate)
        {
            if (!Running || !RoundOpen || Round >= 24 || attacker == victim ||
                !_players.TryGetValue(attacker, out var player) || !_players.TryGetValue(victim, out var fallen) ||
                player.CopiesBought >= 3 || player.CopyTargetRound == Round + 1 ||
                Level(attacker, RandomCatalog.Copycat) == 0) return null;

            var keys = _cards.Where(card => card.Key != RandomCatalog.Copycat && Level(fallen, card) > 0 && CanImprove(player, card))
                .Select(card => card.Key).ToArray();
            if (keys.Length == 0) return null;
            _shuffle(keys);
            var card = Card(keys[0]);
            player.CopyTargetRound = Round + 1;
            player.CopyTarget = card.Key;
            return card.View(Level(player, card) + 1) with { Cost = card.Cost / 2 };
        }
    }

    public float WagerDamageAdjustment(string id)
    {
        lock (_gate)
            return Running && RoundOpen && id != _sealedPlayer && _players.TryGetValue(id, out var player) && player.WagerRound == Round
                ? player.WagerDamageAdjustment : 0;
    }

    private void SettleWagers(int winningSide)
    {
        var card = _cards.FirstOrDefault(item => item.Key == RandomCatalog.Wager);
        if (card is null) return;
        foreach (var player in _players.Values.Where(player => Level(player, card) > 0))
        {
            if (player.WagerRound == Round)
                SetLevel(player, card, 0);
            else if (Round < 24 && winningSide is 2 or 3 && player.Team is 2 or 3)
            {
                player.WagerRound = Round + 1;
                player.WagerDamageAdjustment = player.Team == LogicalTeam(winningSide) ? -0.50f : 0.75f;
            }
        }
    }
}
