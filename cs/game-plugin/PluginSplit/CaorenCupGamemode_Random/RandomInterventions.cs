using CaorenCup.Contracts;

namespace CaorenCup.Gamemodes.Random;

public sealed partial class RandomMatch
{
    private readonly HashSet<string> _pendingDisabled = new(StringComparer.Ordinal);

    internal GameModeResult ScheduleCardBan(string key)
    {
        lock (_gate)
        {
            if (!Running || !RoundOpen || Round is < 1 or >= 24)
                return GameModeResult.Fail("当前没有可以生效的下一回合。");
            if (LevelCard(key) is not { } card || _disabled.Contains(key) || _pendingDisabled.Contains(key))
                return GameModeResult.Fail("卡牌不存在、已禁用或已安排禁用。");
            var remaining = _cards.Where(c => c.Key != key && !_disabled.Contains(c.Key) &&
                !_pendingDisabled.Contains(c.Key)).ToArray();
            if (remaining.Length < 3) return GameModeResult.Fail("禁用后卡池不足 3 张，未更改。");
            _pendingDisabled.Add(key);
            string warning = remaining.Any(c => c.Quality == card.Quality) ? "" :
                card.Quality == "S" ? "无金卡，取消保金，概率转给其他品质。" : "该品质概率转给其他品质。";
            return GameModeResult.Ok($"已禁用「{card.Name}」，下回合起移除持牌并停止抽取，至本局结束。{warning}");
        }
    }

    // At this boundary pending casts are already cancelled. Clear both logical teams
    // even if one has no members online; preparing a hand here would draw twice.
    private void ApplyCardBans()
    {
        foreach (var key in _pendingDisabled)
        {
            _disabled.Add(key);
            var banned = Card(key);
            foreach (var p in _players.Values)
            {
                int level = Level(p, banned);
                if (level > 0) p.Departures[key] = new(level, "已禁用", p.Growth.GetValueOrDefault(key), Round);
                p.Levels.Remove(key);
                p.Growth.Remove(key);
                p.PaidByLevel.Remove(key);
                UpdateActiveSlot(p, key, 0);
                if (p.Locked == key) p.Locked = "";
            }
            foreach (var (team, levels) in _teamLevels)
            {
                levels.Remove(key);
                _teamPayments.Remove((team, key));
                _teamCasters.Remove((team, key));
            }
        }
        _pendingDisabled.Clear();
    }

    internal GameModeResult Distribute(RandomDebugRequest request, IReadOnlyList<string> targets, out string[] changed)
    {
        lock (_gate)
        {
            changed = [];
            if (!Running || !RoundOpen || request.ExpectedRevision != Round) return Stale();
            var card = LevelCard(request.BuffKey);
            if (request.Operation == "coupons")
            {
                if (request.Level <= 0 || request.BuffKey.Length != 0) return GameModeResult.Fail("全员发券数量必须为正整数。");
            }
            else if (request.Operation != "give" || card == null)
                return GameModeResult.Fail("请选择可以发放的卡牌或强化券。");

            var ids = targets.Distinct(StringComparer.Ordinal)
                .Where(id => _identities.TryGetValue(id, out var entry) && entry.Team is 2 or 3).ToArray();
            var applied = new HashSet<string>(StringComparer.Ordinal);
            var teams = new HashSet<int>();
            string failure = "当前没有在线参赛者。";
            foreach (var id in ids)
            {
                var team = _identities[id].Team;
                if (teams.Contains(team)) continue;
                var result = DebugChange(request with { TargetKey = id, ExpectedRevision = 0 });
                if (!result.Success)
                {
                    failure = result.Message;
                    continue;
                }
                if (card?.Scope == "团队") teams.Add(team);
                else applied.Add(id);
            }
            changed = ids.Where(id => applied.Contains(id) || teams.Contains(_identities[id].Team)).ToArray();
            if (changed.Length == 0) return GameModeResult.Fail(failure);
            var audience = changed.Length == ids.Length ? $"全体 {changed.Length} 名在线参赛者" :
                $"{changed.Length}/{ids.Length} 名在线参赛者（{string.Join("、", changed.Select(id => _identities[id].Name))}）";
            var item = card == null ? $"{request.Level} 张强化券" : $"{request.Level} 级「{card.Name}」";
            return GameModeResult.Ok($"已向{audience}发放{item}，立即生效。");
        }
    }

    private GameModeResult AdjustCoupons(Player player, int delta)
    {
        if (delta == 0 || (long)player.Coupons + delta is < 0 or > int.MaxValue)
            return GameModeResult.Fail("券数未改变、余额不足或超过上限。");
        ChangeCoupons(player, delta);
        player.Journal.Add($"管理调整 {delta:+0;-0;0}");
        Tally(player.Id, "adminCoupons", delta);
        player.Revision = ++_revision;
        return GameModeResult.Ok($"强化券 {delta:+0;-0} 张，现有 {player.Coupons} 张。");
    }

    private bool HasUsage(Player player, BuffDefinition card)
    {
        if (card.Key == "extra_jump" && player.ExtraJumpsUsed > 0) return true;
        var owner = UsageOwner(player.Id, card);
        return _uses.Any(entry => entry.Key.Owner == owner &&
            (entry.Key.Key == card.Key || entry.Key.Key.StartsWith(card.Key + "\u001f", StringComparison.Ordinal)) &&
            (entry.Value.Used > 0 || entry.Value.Pending > 0 || entry.Value.NextAllowed > 0));
    }
}
