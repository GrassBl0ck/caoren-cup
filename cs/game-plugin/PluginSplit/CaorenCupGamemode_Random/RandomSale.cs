using CaorenCup.Contracts;

namespace CaorenCup.Gamemodes.Random;

public sealed partial class RandomMatch
{
    private void RecordCardPurchase(Player player, BuffDefinition card, int level, int paid)
    {
        if (paid == 0) return;
        if (card.Scope == "团队")
        {
            var key = (player.Team, card.Key);
            if (!_teamPayments.TryGetValue(key, out var team)) _teamPayments[key] = team = [];
            team[level] = paid;
            return;
        }
        if (!player.PaidByLevel.TryGetValue(card.Key, out var purchases))
            player.PaidByLevel[card.Key] = purchases = [];
        purchases[level] = paid;
    }

    private static void ForgetRemovedPurchases(Player player, string key, int level)
    {
        if (level == 0)
        {
            player.PaidByLevel.Remove(key);
            return;
        }
        if (!player.PaidByLevel.TryGetValue(key, out var purchases)) return;
        foreach (var paidLevel in purchases.Keys.Where(paidLevel => paidLevel > level).ToArray())
            purchases.Remove(paidLevel);
        if (purchases.Count == 0) player.PaidByLevel.Remove(key);
    }

    private static long? QuoteSale(Player player, BuffDefinition card)
    {
        if (card.Scope == "团队") return null;
        var paid = player.PaidByLevel.GetValueOrDefault(card.Key)?.Values.Sum(amount => (long)amount) ?? 0;
        return paid < 0 ? paid : Math.Min((paid + 1) / 2, int.MaxValue - player.Coupons);
    }

    public GameModeResult Sell(string id, string key, long revision, bool freeze)
    {
        lock (_gate)
        {
            if (!CanTrade(freeze) || !_players.TryGetValue(id, out var player) || player.Round != Round)
                return GameModeResult.Fail("只能在回合冻结期间退牌。");
            if (player.Revision != revision) return Stale();
            if (player.PendingActiveKey is not null)
                return GameModeResult.Fail("请先完成主动强化的替换选择。");
            var card = _cards.FirstOrDefault(item => item.Key == key);
            if (card is null || Level(player, card) <= 0)
                return GameModeResult.Fail("你没有这张BUFF。");
            if (QuoteSale(player, card) is not { } delta)
                return GameModeResult.Fail("团队BUFF不能由个人退牌。");
            if (delta < 0 && player.Coupons < -delta)
                return GameModeResult.Fail($"退还 {card.Name} 需归还 {-delta} 张强化券，目前有 {player.Coupons} 张。");

            var change = ChangeCoupons(player, delta);
            RecordTrade(player, RoundEventKind.Sale, change, key);
            player.Journal.Add($"出售 {card.Name} {change:+0;-0;0}");
            player.Refunded += change;
            RemoveSoldCard(player, key);
            player.Revision = ++_revision;
            var settlement = change switch
            {
                > 0 => $"返还 {change} 张强化券。",
                < 0 => $"归还 {-change} 张强化券。",
                _ => "强化券不变。"
            };
            return GameModeResult.Ok($"已退还 {card.Name}。{settlement}");
        }
    }
}
