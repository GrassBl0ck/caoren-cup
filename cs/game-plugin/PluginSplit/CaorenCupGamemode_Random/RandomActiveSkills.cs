using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;

namespace CaorenCup.Gamemodes.Random;

public sealed partial class RandomMatch
{
    private bool CanDraft(Player player, bool window) =>
        CanTrade(window) && player.PurchasesRemaining > 0 && player.PendingActiveKey is null;

    private IReadOnlyList<RandomActiveBinding> ActiveBindings(Player player)
    {
        var result = new List<RandomActiveBinding>(player.ActiveSlots.Length);
        for (var i = 0; i < player.ActiveSlots.Length; i++)
        {
            if (player.ActiveSlots[i] is not { } key) continue;
            var card = Card(key);
            result.Add(new(i + 1, card.View(Level(player, card))));
        }
        return result;
    }

    private static void UpdateActiveSlot(Player player, string key, int level)
    {
        var index = Array.IndexOf(player.ActiveSlots, key);
        if (level == 0)
        {
            if (index < 0) return;
            player.ActiveSlots[index] = null;
            player.PendingActiveKey = null;
        }
        else if (index < 0)
        {
            var empty = Array.IndexOf(player.ActiveSlots, null);
            if (empty >= 0) player.ActiveSlots[empty] = key;
        }
    }

    private GameModeResult CommitPurchase(Player player, BuffDefinition card, int targetLevel)
    {
        var before = player.Coupons;
        var walletChange = ChangeCoupons(player, -(long)card.Cost);
        player.PurchasedCards.Add(card.Key);
        if (player.Locked == card.Key) player.Locked = "";
        SetLevel(player, card, targetLevel);
        RecordCardPurchase(player, card, targetLevel, -walletChange);
        ReconcileOffers(player);
        player.Revision = ++_revision;
        RefreshTeamOffers(player, card);
        var refund = card.Cost < 0 ? $" 返还 {player.Coupons - before} 张强化券。" : "";
        return GameModeResult.Ok($"已获得 {card.Name} · {targetLevel}级。{refund}");
    }

    public GameModeResult ResolveActiveChoice(string id, string discardKey, long revision, bool freeze)
    {
        lock (_gate)
        {
            if (!Running || !RoundOpen) return GameModeResult.Fail("当前没有可替换的主动强化。");
            var player = Get(id);
            if (player.Revision != revision) return Stale();
            if (!freeze || player.PendingActiveKey is not { } key)
                return GameModeResult.Fail("当前没有可替换的主动强化。");
            if (discardKey == key)
            {
                player.PendingActiveKey = null;
                player.Revision = ++_revision;
                return GameModeResult.Ok("已放弃新主动强化，未消耗强化券。");
            }
            var slot = Array.IndexOf(player.ActiveSlots, discardKey);
            if (slot < 0 || !player.Offers.Contains(key))
                return GameModeResult.Fail("主动强化已变化，请重新选择。");
            var card = Card(key);
            if (player.PurchasesRemaining == 0 || player.PurchasedCards.Contains(key) || !CanPayForCard(player, card) ||
                Level(player, card) != 0 || !CanImprove(player, card))
                return GameModeResult.Fail("余额或强化状态已变化，请重新选择。");
            var discarded = Card(discardKey);
            CancelCardTasks(id, discardKey);
            SetLevel(player, discarded, 0);
            player.ActiveSlots[slot] = key;
            var purchase = CommitPurchase(player, card, 1);
            return purchase with { Message = $"{purchase.Message} 已弃掉 {discarded.Name}。" };
        }
    }

    public GameModeResult SkipDraft(string id, long revision, bool freeze)
    {
        lock (_gate)
        {
            if (!Running || !RoundOpen) return GameModeResult.Fail("当前不能跳过选牌。");
            var player = Get(id);
            if (player.Revision != revision) return Stale();
            if (!CanDraft(player, freeze)) return GameModeResult.Fail("当前不能跳过选牌。");
            player.Skipped = true;
            player.Offers = [];
            player.Revision = ++_revision;
            return GameModeResult.Ok(player.PurchasedCards.Count == 0 ? "已跳过本回合选牌。" : "已结束本回合选牌，保留剩余强化券。");
        }
    }

    public bool AllDraftsComplete(IReadOnlyCollection<string> participants)
    {
        lock (_gate)
            return Running && RoundOpen && participants.Count > 0 && participants.All(id =>
                _players.TryGetValue(id, out var player) && player.Round == Round && player.PurchasesRemaining == 0);
    }

    public static float? EarlierReadyFreezeDeadline(int round, float now, float nativeDeadline)
    {
        var requested = now + 10f;
        return round > 1 && float.IsFinite(nativeDeadline) && nativeDeadline > requested ? requested : null;
    }

    public void CancelActiveChoices()
    {
        lock (_gate)
        {
            foreach (var player in _players.Values.Where(player => player.PendingActiveKey is not null))
            {
                player.PendingActiveKey = null;
                player.Revision = ++_revision;
            }
        }
    }
}

public sealed partial class CaorenCupRandomPlugin
{
    private int _draftCutRound;
    private float _nextDraftCheck;

    private void TickDraftFreeze()
    {
        if (!IsRunning || !_match.RoundOpen || _buyEnd != 0 || _draftCutRound == _match.Round ||
            Server.CurrentTime < _nextDraftCheck) return;
        _nextDraftCheck = Server.CurrentTime + 0.1f;
        var participants = Utilities.GetPlayers()
            .Where(player => OnlineHuman(player) && Participant(player) && player.PawnIsAlive)
            .Select(Id).ToArray();
        TryShortenDraftFreeze(participants);
    }

    private bool TryShortenDraftFreeze(IReadOnlyCollection<string> participants)
    {
        if (_draftCutRound == _match.Round || !_match.AllDraftsComplete(participants)) return false;
        var proxy = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules").FirstOrDefault();
        if (proxy?.GameRules is not
            {
                WarmupPeriod: false, FreezePeriod: true, MatchWaitingForResume: false,
                CTTimeOutActive: false, TerroristTimeOutActive: false, TechnicalTimeOut: false
            } rules || rules.TotalRoundsPlayed + 1 != _match.Round) return false;
        if (RandomMatch.EarlierReadyFreezeDeadline(_match.Round, Server.CurrentTime, rules.RoundStartTime) is not { } deadline)
            return false;

        // During freeze, the engine uses RoundStartTime as its unlock deadline. FreezeTime
        // remains the configured duration, so changing the deadline affects this round only.
        rules.RoundStartTime = deadline;
        Utilities.SetStateChanged(proxy, "CCSGameRulesProxy", "m_pGameRules");
        _draftCutRound = _match.Round;
        return true;
    }
}
