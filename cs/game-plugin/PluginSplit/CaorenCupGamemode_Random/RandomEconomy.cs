using CaorenCup.Contracts;

namespace CaorenCup.Gamemodes.Random;

public enum RandomPerformanceEvent { Kill, Death, Assist, Plant, Defuse }
public readonly record struct CouponAward(int Awarded, int RoundPerformanceTotal);

public sealed partial class RandomMatch
{
    private readonly Dictionary<int, Dictionary<string, int>> _teamLevels = new();

    private void ClearMatch()
    {
        Settings = RandomCatalog.Economy;
        _disabled.Clear();
        _disabled.UnionWith(_initialDisabled);
        _pendingDisabled.Clear();
        ResetCombatBook();
        LastReport = null;
        _players.Clear();
        _identities.Clear();
        _teamLevels.Clear();
        _teamPayments.Clear();
        _spentBlackHoleTeams.Clear();
        _teamCasters.Clear();
        _statements.Clear();
        _oldEraSpent = false;
        _uses.Clear();
        _pending.Clear();
    }

    private int LogicalTeam(int side) => Round <= 12 ? side : 5 - side;

    private int Level(Player player, BuffDefinition card)
    {
        if (card.Scope != "团队") return BlackHoleUnavailable(player, card) ? 0 : player.Levels.GetValueOrDefault(card.Key);
        return _teamLevels.TryGetValue(player.Team, out var levels) ? levels.GetValueOrDefault(card.Key) : 0;
    }

    private BuffDefinition? LevelCard(string key)
    {
        if (_levelCards is not null) return key is null ? null : _levelCards.GetValueOrDefault(key);
        foreach (var card in _cards)
            if (card.Key == key) return card;
        return null;
    }

    public int Level(string id, string key)
    {
        lock (_gate)
        {
            var card = LevelCard(key);
            return card is not null && _players.TryGetValue(id, out var player) ? Level(player, card) : 0;
        }
    }

    private void SetLevel(Player player, BuffDefinition card, int level)
    {
        var levels = player.Levels;
        if (card.Scope == "团队")
        {
            if (_teamPayments.TryGetValue((player.Team, card.Key), out var paid))
            {
                foreach (int removed in paid.Keys.Where(n => n > level).ToArray()) paid.Remove(removed);
                if (paid.Count == 0) _teamPayments.Remove((player.Team, card.Key));
            }
            if (!_teamLevels.TryGetValue(player.Team, out levels))
                _teamLevels[player.Team] = levels = new(StringComparer.Ordinal);
        }
        if (card.Scope != "团队") ForgetRemovedPurchases(player, card.Key, level);
        if (level == 0) levels.Remove(card.Key);
        else
        {
            levels[card.Key] = level;
            Use(UsageOwner(player.Id, card), card.Key);
        }
        if (card.Active)
        {
            if (card.Scope == "团队") SetTeamCaster(player, card.Key, level);
            else UpdateActiveSlot(player, card.Key, level);
        }
        if (level > 0 && card.Key == RandomCatalog.OldEra && !_oldEraSpent) ConsumeOldEra();
    }

    private RandomBuffView[] Owned(Player player, bool includeSaleQuote = false) =>
        _cards.Where(card => Level(player, card) > 0)
            .Select(card => card.View(Level(player, card)) with
            {
                SaleCouponDelta = includeSaleQuote ? QuoteSale(player, card) : null
            }).ToArray();

    public IReadOnlyList<RandomBuffView> Owned(string id)
    {
        lock (_gate) return _players.TryGetValue(id, out var player) ? Owned(player) : [];
    }

    private void ReconcileOffers(Player player, bool replacing = false)
    {
        // A replacement reserves the discarded slot until the new card takes it.
        if (!replacing) SyncTeamSlots(player);
        var eligible = Eligible(player).ToDictionary(card => card.Key, StringComparer.Ordinal);
        if (!eligible.ContainsKey(player.Locked)) player.Locked = "";
        if (player.Skipped || !RoundOpen || !Trading || player.Round != Round) return;

        var retained = player.Offers.Where(eligible.ContainsKey).ToHashSet(StringComparer.Ordinal);
        var vacancies = Math.Min(3, eligible.Count) - retained.Count;
        var replacements = new Queue<string>();
        foreach (var oldKey in player.Offers.Where(key => !retained.Contains(key)))
        {
            if (replacements.Count == vacancies) break;
            // Rebuying after undo must reproduce the original refill, not roll a free card.
            if (player.Refills.TryGetValue(oldKey, out var cached) && eligible.ContainsKey(cached) && retained.Add(cached))
                replacements.Enqueue(cached);
        }
        foreach (var key in Draw(eligible.Values.Where(card => !retained.Contains(card.Key)), vacancies - replacements.Count))
            replacements.Enqueue(key);
        var offers = new List<string>(3);
        foreach (var key in player.Offers)
        {
            if (eligible.ContainsKey(key)) offers.Add(key);
            else if (replacements.TryDequeue(out var replacement))
            {
                player.Refills[key] = replacement;
                offers.Add(replacement);
            }
        }
        offers.AddRange(replacements);
        player.Offers = offers.ToArray();
        if (player.PendingActiveKey is { } pending &&
            (!player.Offers.Contains(pending) || Level(player, Card(pending)) > 0)) player.PendingActiveKey = null;
    }

    private static int ChangeCoupons(Player player, long delta)
    {
        var previous = player.Coupons;
        player.Coupons = (int)Math.Min((long)previous + delta, int.MaxValue);
        return player.Coupons - previous;
    }

    private void RefreshTeamOffers(Player source, BuffDefinition card)
    {
        if (card.Scope != "团队") return;
        foreach (var player in _players.Values.Where(player => player.Team == source.Team))
        {
            ReconcileOffers(player);
            player.Revision = ++_revision;
        }
    }

    public GameModeResult SetLock(string id, string key, long revision, bool window)
    {
        lock (_gate)
        {
            if (!Running) return GameModeResult.Fail("随机乱斗未运行。");
            var player = Get(id);
            if (revision != player.Revision) return Stale();
            if (!CanTrade(window)) return GameModeResult.Fail("强化交易已结束。");
            if (key.Length > 0 && !CanDraft(player, window)) return GameModeResult.Fail("当前不能锁定新卡。");
            if (key.Length > 0 && !player.Offers.Contains(key))
                return GameModeResult.Fail("只能锁定当前候选卡。");
            player.Locked = key;
            player.Revision = ++_revision;
            return GameModeResult.Ok(key.Length == 0 ? "已解除锁卡。" : $"已锁定 {Card(key).Name}，后续回合继续保留。");
        }
    }

    public CouponAward AwardPerformance(string id, RandomPerformanceEvent kind, string eventId)
    {
        lock (_gate)
        {
            if (!Running || !RoundOpen || Round < 1 || string.IsNullOrWhiteSpace(eventId)) return default;
            var player = Get(id);
            if (!player.RewardEvents.Add($"{kind}:{eventId}")) return new(0, player.PerformanceCoupons);
            var amount = kind == RandomPerformanceEvent.Kill ? Settings.KillCoupons : Settings.OtherPerformanceCoupons;
            amount = Math.Min(amount, Math.Max(0, Settings.PerformanceCap - player.PerformanceCoupons));
            amount = ChangeCoupons(player, amount);
            player.PerformanceCoupons += amount;
            if (amount > 0)
            {
                Tally(id, "earned:" + kind, amount);
                Tally(id, "credited:" + kind);
                player.Revision = ++_revision;
            }
            return new(amount, player.PerformanceCoupons);
        }
    }

    public int Growth(string id, string key)
    {
        lock (_gate) return _players.TryGetValue(id, out var player) ? player.Growth.GetValueOrDefault(key) : 0;
    }

    public bool AddGrowth(string id, string key)
    {
        lock (_gate)
        {
            if (key is not (RandomCatalog.Tank or RandomCatalog.Light or ReferenceBuffs.ChickenGrowth) || Level(id, key) == 0) return false;
            var player = Get(id);
            var current = player.Growth.GetValueOrDefault(key);
            if (current >= (key == ReferenceBuffs.ChickenGrowth ? 8 : 5)) return false;
            player.Growth[key] = current + 1;
            player.Revision = ++_revision;
            return true;
        }
    }

    public GameModeResult DebugChange(RandomDebugRequest request) => DebugChange(request, false);

    internal GameModeResult DebugChange(RandomDebugRequest request, bool engineUsage)
    {
        lock (_gate)
        {
            if (!Running || !RoundOpen) return GameModeResult.Fail("请先启动随机乱斗对局。");
            if (string.IsNullOrWhiteSpace(request.TargetKey) || !_identities.ContainsKey(request.TargetKey))
                return GameModeResult.Fail("目标已失效，请重新选择玩家。");
            var player = Get(request.TargetKey);
            if (request.TeamScope && player.Team is not (2 or 3)) return GameModeResult.Fail("目标需要加入参赛队伍。");
            if (request.ExpectedRevision != 0 && request.ExpectedRevision != player.Revision) return Stale();
            var operation = request.Operation.ToLowerInvariant();
            if (operation == "coupons" && !request.TeamScope && request.BuffKey.Length == 0)
                return AdjustCoupons(player, request.Level);
            var card = _cards.FirstOrDefault(item => item.Key == request.BuffKey);
            if (operation is "clear" or "reset" && request.BuffKey.Length == 0)
            {
                var selected = _cards.Where(item => (item.Scope == "团队") == request.TeamScope &&
                    Level(player, item) > 0).ToArray();
                if (selected.Length == 0) return GameModeResult.Fail("指定范围没有持牌。");
                if (operation == "reset" && !engineUsage && !selected.Any(item => HasUsage(player, item)))
                    return GameModeResult.Fail("没有需要重置的次数或冷却。");
                foreach (var selectedCard in selected)
                {
                    if (operation == "clear")
                    {
                        CancelCardTasks(request.TargetKey, selectedCard.Key);
                        ForgetUndo(player, selectedCard.Key);
                        SetLevel(player, selectedCard, 0);
                    }
                    else ResetUsage(request.TargetKey, selectedCard.Key);
                }
                if (operation == "clear" && !request.TeamScope) player.Growth.Clear();
                ReconcileOffers(player);
                foreach (var selectedCard in selected) RefreshTeamOffers(player, selectedCard);
                player.Revision = ++_revision;
                return GameModeResult.Ok(operation == "clear" ? "已清空指定范围的BUFF。" : "已重置指定范围的本回合次数与冷却。");
            }
            if (card is null) return GameModeResult.Fail("未找到该BUFF。");
            if (operation is "give" or "set" && _disabled.Contains(card.Key)) return GameModeResult.Fail("该牌已禁用。");
            if (request.TeamScope && card.Scope != "团队") return GameModeResult.Fail("这张卡只作用于目标个人。");
            if (card.Scope == "团队" && player.Team is not (2 or 3)) return GameModeResult.Fail("目标需要加入参赛队伍。");
            if (operation == "reset")
            {
                if (Level(player, card) == 0 || !engineUsage && !HasUsage(player, card))
                    return GameModeResult.Fail("未持有该牌或没有需要重置的次数与冷却。");
                ResetUsage(request.TargetKey, card.Key);
                player.Revision = ++_revision;
                return GameModeResult.Ok($"已重置 {card.Name} 的本回合次数与冷却。");
            }
            if (operation is not ("give" or "set" or "remove")) return GameModeResult.Fail("不支持的测试操作。");
            var desired = operation == "remove" ? 0 : request.Level;
            if (desired > 0 && card.Key == RandomCatalog.OldEra && _oldEraSpent &&
                Level(player, card) == 0) return GameModeResult.Fail("时代变回去了在本场已用过。");
            if (desired > 0 && BlackHoleUnavailable(player, card))
                return GameModeResult.Fail("目标未参赛或所属队伍的末日黑洞额度已用完。");
            if (desired < 0 || desired > (card.Repeatable ? 24 : card.MaxLevel) || (desired == 0 && operation != "remove"))
                return GameModeResult.Fail($"等级范围为1至{card.MaxLevel}。");
            var previous = Level(player, card);
            if (previous == desired || operation == "give" && previous > desired)
                return GameModeResult.Fail("目标已拥有相同或更高的指定等级。");
            if (card.Active && previous == 0 && desired > 0 && player.ActiveSlots.All(slot => slot is not null))
                return GameModeResult.Fail("目标主动技能已满，请先移除一张。");
            CancelCardTasks(request.TargetKey, card.Key);
            ForgetUndo(player, card.Key);
            SetLevel(player, card, desired);
            if (desired == 0) player.Growth.Remove(card.Key);
            ReconcileOffers(player);
            RefreshTeamOffers(player, card);
            player.Revision = ++_revision;
            return GameModeResult.Ok(desired == 0 ? $"已移除 {card.Name}。" : $"已设置 {card.Name} 为{desired}级。");
        }
    }

    public int ExtraJumpsUsed(string id)
    {
        lock (_gate) return _players.TryGetValue(id, out var player) ? player.ExtraJumpsUsed : 0;
    }

    public void SetExtraJumpsUsed(string id, int used)
    {
        lock (_gate)
        {
            if (Running && RoundOpen && _players.TryGetValue(id, out var player))
                player.ExtraJumpsUsed = Math.Max(0, used);
        }
    }
}
