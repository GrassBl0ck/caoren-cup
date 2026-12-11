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

    private RandomBuffView OfferView(Player player, BuffDefinition card) =>
        card.View(Level(player, card) + 1);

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
