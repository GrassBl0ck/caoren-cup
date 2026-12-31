using CaotaiCup.Contracts;

namespace CaotaiCup.Gamemodes.Random;

public sealed partial class RandomMatch
{
    private sealed record ReplacedCard(BuffDefinition Card, int Level, int Growth,
        Dictionary<int, int>? Payments, int Refund, Receipt? EarlierPurchase);

    // Save only the effects of this purchase. A later refresh, exchange or base upgrade
    // has its own cost and must not be rolled back together with the card.
    private sealed record Receipt(RoundEventId Event, int Level, int Paid, int Page, bool FromPage,
        bool WasLocked, bool Directed, ReplacedCard? Replaced);

    private static bool CanPay(Player player, int price) =>
        price <= player.Coupons && (long)player.Coupons - price <= int.MaxValue;

    private static void ForgetUndo(Player player, string key)
    {
        player.Receipts.Remove(key);
        foreach (var pair in player.Receipts.ToArray())
            if (pair.Value.Replaced?.Card.Key == key) player.Receipts.Remove(pair.Key);
    }

    private GameModeResult CommitPurchase(Player player, BuffDefinition card, int targetLevel,
        bool directed = false, BuffDefinition? discard = null)
    {
        var price = OfferPrice(player, card, directed);
        var transaction = new RoundEventId(_journal.Current, RoundEventKind.Purchase, player.Revision);
        var fromPage = player.Offers.Contains(card.Key);
        var locked = player.Locked == card.Key;
        ReplacedCard? replaced = null;
        if (discard != null)
        {
            if (QuoteSale(player, discard) is not { } delta)
                return GameModeResult.Fail("团队技能不能由个人替换，请选择其他槽位。");
            if ((long)player.Coupons + delta - price is < 0 or > int.MaxValue)
                return GameModeResult.Fail("余额不足或返券后超过上限。");
            replaced = new(discard, Level(player, discard), player.Growth.GetValueOrDefault(discard.Key),
                player.PaidByLevel.GetValueOrDefault(discard.Key), (int)delta, player.Receipts.GetValueOrDefault(discard.Key));
        }

        if (!_journal.TryRecord(transaction, new(player.Id, price, card.Key))) return Stale();
        if (replaced != null)
        {
            var old = replaced.Card.Key;
            int slot = Array.IndexOf(player.ActiveSlots, old);
            RecordTrade(player, RoundEventKind.Sale, replaced.Refund, old);
            RemoveSoldCard(player, old, replacing: true);
            player.ActiveSlots[slot] = card.Key;
            player.Journal.Add($"出售返还 +{replaced.Refund}");
            player.Refunded += replaced.Refund;
        }
        ChangeCoupons(player, (long)(replaced?.Refund ?? 0) - price);
        player.Spent += price;
        player.PurchasedCards.Add(card.Key);
        if (directed) player.DirectedUsed = true;
        if (locked) player.Locked = "";
        SetLevel(player, card, targetLevel);
        RecordCardPurchase(player, card, targetLevel, price);
        TradeStats(player, card, targetLevel, price, directed, 1);
        if (card.Scope != "团队")
            player.Receipts[card.Key] = new(transaction, targetLevel, price, player.Rerolls,
                fromPage, locked, directed, replaced);
        ReconcileOffers(player);
        player.Revision = ++_revision;
        RefreshTeamOffers(player, card);
        var refund = price < 0 ? $" 返还 {-price} 张强化券。" : "";
        if (replaced != null) refund = $" 已出售{replaced.Card.Name}，返还 {replaced.Refund} 券。";
        return GameModeResult.Ok($"已获得 {card.Name} · {targetLevel}级。{refund}");
    }

    public GameModeResult UndoPurchase(string id, string key, long revision, bool freeze)
    {
        lock (_gate)
        {
            if (!CanTrade(freeze) || !_players.TryGetValue(id, out var p) || p.Round != Round)
                return GameModeResult.Fail("仅冻结期间可以撤销本回合购卡。");
            if (p.Revision != revision) return Stale();
            if (p.PendingActiveKey != null || !p.Receipts.TryGetValue(key, out var receipt) ||
                LevelCard(key) is not { Scope: "个人" } card || Level(p, card) != receipt.Level)
                return GameModeResult.Fail("这张牌没有可撤销的购买记录。");
            long refund = (long)receipt.Paid - (receipt.Replaced?.Refund ?? 0);
            if (p.Coupons + refund < 0)
                return GameModeResult.Fail($"撤销需归还 {-refund} 张强化券，目前有 {p.Coupons} 张。");
            if (p.Coupons + refund > int.MaxValue)
                return GameModeResult.Fail("撤销后强化券余额会超过上限。");
            int slot = Array.IndexOf(p.ActiveSlots, key);
            if (receipt.Replaced is { } previous && (slot < 0 || Level(p, previous.Card) != 0 ||
                BlackHoleUnavailable(p, previous.Card))) return Stale();
            if (!_journal.TryUndo(receipt.Event, id, out _)) return Stale();

            CancelCardTasks(id, key);
            p.Receipts.Remove(key);
            p.PurchasedCards.Remove(key);
            if (receipt.Directed) p.DirectedUsed = false;
            ChangeCoupons(p, refund);
            p.Spent -= receipt.Paid;
            TradeStats(p, card, receipt.Level, receipt.Paid, receipt.Directed, -1);
            SetLevel(p, card, receipt.Level - 1);
            if (receipt.Level == 1) p.Growth.Remove(key);
            if (key == RandomCatalog.OldEra)
            {
                _oldEraSpent = false;
                // The global purchase may have left other shops short in a small pool.
                foreach (var other in _players.Values)
                {
                    if (other == p || other.Offers.Length >= 3) continue;
                    var count = other.Offers.Length;
                    ReconcileOffers(other);
                    if (other.Offers.Length != count) other.Revision = ++_revision;
                }
            }
            if (receipt.Replaced is { } old)
            {
                var oldKey = old.Card.Key;
                p.Departures.Remove(oldKey);
                p.Sold.Remove(oldKey);
                p.ActiveSlots[slot] = oldKey;
                SetLevel(p, old.Card, old.Level);
                if (old.Growth > 0) p.Growth[oldKey] = old.Growth;
                if (old.Payments != null) p.PaidByLevel[oldKey] = old.Payments;
                if (old.EarlierPurchase != null) p.Receipts[oldKey] = old.EarlierPurchase;
                p.Journal.Add($"撤销出售 -{old.Refund}");
                p.Refunded -= old.Refund;
            }
            // A refresh supersedes the original page, but never the refund or purchase allowance.
            if (p.Rerolls == receipt.Page && receipt.FromPage)
            {
                // Replay the remaining purchases against the original page. Slot indices alone
                // are insufficient if a second purchase consumed the first one's refill.
                if (!p.Skipped) p.Offers = p.PageStart;
                if (receipt.WasLocked && p.Locked.Length == 0) p.Locked = key;
            }
            ReconcileOffers(p);
            // 跳过会清空可见候选，但仍合法的锁牌要保留到下一轮。
            if (!p.Skipped && !p.Offers.Contains(p.Locked)) p.Locked = "";
            p.Revision = ++_revision;
            var status = p.Skipped ? "本回合已跳过，不再选牌。" : "";
            return GameModeResult.Ok($"已撤销{card.Name}，当前剩余 {p.Coupons} 券。{status}");
        }
    }

    private void RemoveSoldCard(Player player, string key, bool replacing = false)
    {
        Archive(player, key, "已出售");
        CancelCardTasks(player.Id, key);
        SetLevel(player, Card(key), 0);
        player.Growth.Remove(key);
        player.Receipts.Remove(key);
        player.Sold.Add(key);
        ReconcileOffers(player, replacing);
    }
}
