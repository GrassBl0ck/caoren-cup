using CaorenCup.Contracts;

namespace CaorenCup.Gamemodes.Random;

public sealed partial class RandomMatch
{
    private bool CanImprove(Player player, BuffDefinition card)
    {
        if (_disabled.Contains(card.Key) || BlackHoleUnavailable(player, card)) return false;
        if (card.Key == RandomCatalog.OldEra && _oldEraSpent) return false;
        if (card.Repeatable) return true;
        var level = Level(player, card);
        if (level >= card.MaxLevel) return false;
        if (card.Key != RandomCatalog.GrenadeReserve) return true;
        var nuke = player.Levels.GetValueOrDefault(RandomCatalog.Nuke);
        return RandomGrenadeCapacity.Get("weapon_flashbang", level, nuke) != RandomGrenadeCapacity.Get("weapon_flashbang", level + 1, nuke)
            || RandomGrenadeCapacity.Get("weapon_smokegrenade", level, nuke) != RandomGrenadeCapacity.Get("weapon_smokegrenade", level + 1, nuke);
    }

    private RandomBuffView OfferView(Player player, BuffDefinition card, bool directed = false) =>
        card.View(Level(player, card) + 1) with { Cost = OfferPrice(player, card, directed) };

    internal void ExpireWager(string id)
    {
        lock (_gate)
        {
            if (_players.TryGetValue(id, out var player)) RemoveWager(player);
        }
    }

    private void RemoveWager(Player player)
    {
        Archive(player, RandomCatalog.Wager, "已过期");
        if (!player.Levels.Remove(RandomCatalog.Wager)) return;
        player.PaidByLevel.Remove(RandomCatalog.Wager);
        player.Revision = ++_revision;
    }

    private void SettleWagers(int winningSide)
    {
        foreach (var player in _players.Values) RemoveWager(player);
    }
}
