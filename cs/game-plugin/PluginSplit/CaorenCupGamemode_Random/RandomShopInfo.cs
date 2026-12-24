using CaorenCup.Contracts;
using CounterStrikeSharp.API.Core;

namespace CaorenCup.Gamemodes.Random;

public sealed partial class RandomMatch
{
    private readonly Dictionary<(int Team, string Key), Dictionary<int, int>> _teamPayments = [];

    public RandomShopInfo? ShopInfo(string id, string selectedKey, long revision)
    {
        lock (_gate)
        {
            if (!Running || !_players.TryGetValue(id, out var player) || player.Revision != revision)
                return null;
            long? invested = null;
            RandomBuffView? next = null;
            if (LevelCard(selectedKey) is { } card && Level(player, card) is var level && level > 0)
            {
                var payments = card.Scope == "团队"
                    ? _teamPayments.GetValueOrDefault((player.Team, card.Key))
                    : player.PaidByLevel.GetValueOrDefault(card.Key);
                invested = payments?.Values.Sum(value => (long)value) ?? 0;
                if (level < card.MaxLevel) next = card.View(level + 1);
            }
            return new(Settings.PurchaseLimit, Settings.DirectedInterval,
                Enum.GetValues<RandomBaseStat>().Select(stat =>
                {
                    int current = player.BaseLevels.Level(stat);
                    return new RandomBaseChange(stat, current, current + 1, Bonus(stat, current), Bonus(stat, current + 1));
                }).ToArray(), invested, next);
        }
    }

    private static float Bonus(RandomBaseStat stat, int level) => stat switch
    {
        RandomBaseStat.Speed => RandomAttributes.UpgradedSpeed(0, level),
        RandomBaseStat.Health => RandomAttributes.UpgradedHealth(0, level),
        RandomBaseStat.Damage => (RandomAttributes.UpgradedDamage(1, level) - 1) * 100,
        _ => throw new ArgumentOutOfRangeException(nameof(stat))
    };
}

public sealed partial class CaorenCupRandomPlugin
{
    public RandomShopInfo? GetShopInfo(CCSPlayerController player, string selectedKey, long revision) =>
        Participant(player) ? _match.ShopInfo(Id(player), selectedKey, revision) : null;
}
