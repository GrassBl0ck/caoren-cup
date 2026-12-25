using CaorenCup.Contracts;

namespace CaorenCup.Gamemodes.Random;

public sealed partial class RandomMatch
{
    // The snapshot and report never hold controllers, pawn handles or live player objects.
    private sealed record Departed(int Level, string State, int Growth, int Round);
    private string? _planter;
    private bool _bombResolved;
    internal RoundReport? LastReport { get; private set; }

    internal long Stat(string id, string key)
    {
        lock (_gate)
            return _players.TryGetValue(id, out var p) && p.Round == Round
                ? p.RoundStats.GetValueOrDefault(key) : 0;
    }

    internal void Tally(string id, string key, long value = 1, bool peak = false)
    {
        lock (_gate)
        {
            if (!Running || !RoundOpen || !_players.TryGetValue(id, out var p) || p.Round != Round) return;
            long previous = p.RoundStats.GetValueOrDefault(key);
            p.RoundStats[key] = peak ? Math.Max(previous, value) : previous + value;
        }
    }

    internal bool Plant(string id)
    {
        lock (_gate)
        {
            if (!RoundOpen || Trading || _planter != null || _bombResolved) return false;
            _planter = id;
            Record(id, "plant");
            Tally(id, "bombPoints");
            return true;
        }
    }

    internal bool Defuse(string id, float? secondsLeft)
    {
        lock (_gate)
        {
            if (!RoundOpen || Trading || _bombResolved) return false;
            _bombResolved = true;
            Record(id, "defuse");
            bool lastSecond = secondsLeft is >= 0 and <= 1;
            Tally(id, "bombPoints", lastSecond ? 3 : 2);
            if (lastSecond) Tally(id, "lastDefuse");
            return true;
        }
    }

    internal bool Explode()
    {
        lock (_gate)
        {
            if (!RoundOpen || Trading || _bombResolved || _planter == null) return false;
            _bombResolved = true;
            Tally(_planter, "explode");
            Tally(_planter, "bombPoints");
            return true;
        }
    }

    private void TradeStats(Player p, BuffDefinition card, int level, int paid, bool directed, int sign)
    {
        p.Invested[card.Key] = p.Invested.GetValueOrDefault(card.Key) + sign * (long)paid;
        string action = directed ? "directed" : level > 1 ? "upgrade" : "purchase";
        var label = sign < 0 ? "撤销" : directed ? "定向升级" : level > 1 ? "升级" : "购买";
        p.Journal.Add($"{label} {card.Name} Lv.{level} {-sign * paid:+0;-0;0}");
        Tally(p.Id, action, sign);
        Tally(p.Id, action + "Cost", sign * (long)paid);
        if (card.Quality == "S") Tally(p.Id, "goldBuy", sign);
        else if (card.Quality == "A") Tally(p.Id, "purpleBuy", sign);
        else if (card.Quality == "B") Tally(p.Id, "blueBuy", sign);
    }

    private void Archive(Player p, string key, string state)
    {
        int level = p.Levels.GetValueOrDefault(key);
        if (level > 0)
            p.Departures[key] = new(level, state, p.Growth.GetValueOrDefault(key), Round);
    }

    private static string CoreGroup(string key) => key switch
    {
        "soft_landing" or "chicken_charge" or "battering_ram" or "fire_feast" or "cluster_he" or
        "death_bombs" or "ghost_delivery" or "nuke" or "toxic_smoke" or "grenade_split" or
        "extra_trajectories" or "gun_bleed" or "kill_he" or "black_hole" or "leg_hit" or
        "sniper_specialist" or "combat_overdrive" or "old_era" => "输出核心",
        "stable_armor" or "death_insurance" or "death_return" or "army_together" or "time_resist" or
        "tank_engine" or "smoke_regen" or "lifesteal" or "field_repair" or "pistol_master" or
        "damage_rewind" or "last_chance" or "blood_he" or "chicken_growth" => "生存核心",
        "friendly_medic" or "team_rescue" or "best_partners" or "combat_insight" or
        "arsenal" or "flash_chain" or "earth_wall" or "root_bomb" => "辅助核心",
        _ => ""
    };

    private BuildCard[] FinalBuild(Player p)
    {
        var result = new List<BuildCard>();
        var cores = new Dictionary<string, (int Index, double Weight)>();
        foreach (var card in _cards)
        {
            int level = Level(p, card);
            bool current = level > 0;
            string state;
            int growth;
            if (current)
            {
                state = card.Scope == "团队" ? "团队" : card.Active ? "主动" : "被动";
                growth = p.Growth.GetValueOrDefault(card.Key);
            }
            else if (p.Departures.TryGetValue(card.Key, out var old))
            {
                state = old.State;
                growth = old.Growth;
                level = old.Level;
            }
            else continue;

            var (text, weight) = Contribution(p.Id, card.Key);
            string group = CoreGroup(card.Key);
            if (current && group.Length > 0 && weight > 0 && double.IsFinite(weight) &&
                (!cores.TryGetValue(group, out var previous) || weight > previous.Weight))
                cores[group] = (result.Count, weight);
            var facts = new List<string>();
            if (growth > 0) facts.Add($"成长 {growth} 层");
            if (!current) facts.Add($"第 {p.Departures[card.Key].Round} 回合{state}");
            var paid = p.Invested.GetValueOrDefault(card.Key);
            if (paid > 0) facts.Add($"投入 {paid} 券");
            if (!string.IsNullOrWhiteSpace(text)) facts.Add(text);
            result.Add(new(card.Key, card.Name, card.Quality, level, state, string.Join(" · ", facts))
            {
                Evidence = MatchJournal.Enabled ? _cardProof.GetValueOrDefault((p.Id, card.Key))?.Snapshot() : null,
                Growth = growth, MaxLevel = card.MaxLevel,
                Description = card.View(level).DetailedDescription
            });
        }
        foreach (var (group, core) in cores)
        {
            var card = result[core.Index];
            result[core.Index] = card with { Core = true, Contribution = group + " · " + card.Contribution };
        }
        return result.ToArray();
    }

    private TicketSummary Tickets(Player p)
    {
        var income = new List<string>();
        foreach (var (kind, title) in RewardLabels)
        {
            long received = p.RoundStats.GetValueOrDefault("earned:" + kind);
            if (received > 0)
                income.Add($"{title} ×{p.RoundStats["credited:" + kind]} +{received}");
        }
        long adjustment = p.RoundStats.GetValueOrDefault("adminCoupons");
        if (adjustment != 0) income.Add($"管理调整 {adjustment:+0;-0}");
        var hints = new List<string>();
        int grant = Round < 24 ? Math.Min(RoundIncome, int.MaxValue - p.Coupons) : 0;
        if (Round < 24)
        {
            if (Round == 12) hints.Add("下半场换边，强化和券保留");
            if (Round == 23) hints.Add("最终回合");
            if (Settings.IsDirected(Round + 1))
                hints.Add(Settings.DirectedExtraSeconds > 0 ? $"定向升级 · 冻结多 {Settings.DirectedExtraSeconds} 秒" : "定向升级");
            if (!_pendingDisabled.Contains(p.Locked) && p.Locked.Length != 0 && LevelCard(p.Locked) is { } card && CanImprove(p, card))
            {
                int cost = OfferPrice(p, card);
                int missing = cost - (p.Coupons + grant);
                hints.Add($"已锁 {card.Name} {cost} 券 · " + (missing > 0 ? $"还差 {missing} 券" : "可购买"));
            }
        }
        return new(p.Coupons, p.PerformanceCoupons, Settings.PerformanceCap, grant,
            string.Join("　", income), string.Join("　", hints));
    }

    private static readonly (RandomPerformanceEvent Kind, string Title)[] RewardLabels =
    [
        (RandomPerformanceEvent.Kill, "击杀"), (RandomPerformanceEvent.Assist, "助攻"),
        (RandomPerformanceEvent.Death, "阵亡"), (RandomPerformanceEvent.Plant, "安包"),
        (RandomPerformanceEvent.Defuse, "拆包")
    ];

    internal static int LogicalWinner(int number, int winner) =>
        winner is not (2 or 3) ? 0 : number > 12 ? 5 - winner : winner;

    private void SealReport(int winningSide)
    {
        int winner = LogicalWinner(Round, winningSide);
        var lines = new List<MatchLine>();
        foreach (var p in _players.Values)
        {
            if (p.Round != Round || p.Team is not (2 or 3) ||
                !_identities.TryGetValue(p.Id, out var identity) || identity.IsBot) continue;
            var stats = p.RoundStats;
            stats["coupons"] = (long)p.Grant + p.PerformanceCoupons + p.Exchanges;
            stats["performance"] = p.PerformanceCoupons;
            stats["spent"] = p.Spent;
            stats["refund"] = p.Refunded;
            stats["sale"] = p.Sold.Count;
            stats["paidReroll"] = Math.Max(0, p.Rerolls - Settings.FreeRerolls);
            stats["reroll"] = p.Rerolls;
            stats["exchange"] = p.Exchanges;
            var cards = FinalBuild(p);
            var held = cards.Where(b => b.State is "主动" or "被动" or "团队").ToArray();
            stats["owned"] = held.Length;
            stats["gold"] = held.Count(b => b.Quality == "S");
            stats["maxed"] = held.Count(b => b.Level > 1 && b.Level == LevelCard(b.Key)?.MaxLevel);
            stats["baseLevels"] = p.BaseLevels.Health + p.BaseLevels.Damage + p.BaseLevels.Speed;
            foreach (var draw in p.Draws) p.Honors.Draw(draw.Chance, draw.Gold);
            p.Honors.Finish(stats, winner != 0 && winner != p.Team);
            int Count(string key) => (int)Math.Clamp(stats.GetValueOrDefault(key), 0, int.MaxValue);
            lines.Add(new(p.Id, identity.Name, p.Team, Count("kill"), Count("death"), Count("assist"), Count("damage"),
                $"安包 {Count("plant")} · 拆包 {Count("defuse")} · 有效治疗 {Count("healTeam")}")
            {
                Tickets = Tickets(p), Cards = cards,
                OpeningBuild = p.OpeningBuild, OpeningSlots = p.OpeningSlots,
                Slots = MatchJournal.Enabled ? p.ActiveSlots.ToArray() : [],
                Trades = MatchJournal.Enabled ? p.Journal.ToArray() : [],
                Levels = !MatchJournal.Enabled ? null : new Dictionary<string, int> { ["生命"] = p.BaseLevels.Health, ["移速"] = p.BaseLevels.Speed, ["伤害"] = p.BaseLevels.Damage },
                Metrics = !MatchJournal.Enabled ? null : new Dictionary<string, long>(stats)
                {
                    ["opening"] = p.OpeningBalance, ["grant"] = p.Grant, ["closing"] = p.Coupons
                },
                Economy = p.Honors.Economy(p.Coupons, p.BaseLevels)
            });
        }
        LastReport = new(Round, winningSide, "random", "随机乱斗",
            winner == 0 ? "回合平局" : winningSide == 2 ? "T 方获胜" : "CT 方获胜",
            "", "", lines.ToArray(), [])
        {
            Swapped = Round > 12,
            RuleVersion = RandomCatalog.RuleVersion,
            Rules = new Dictionary<string,string>
            {
                ["每回合发券"] = RoundIncome.ToString(),
                ["表现券上限"] = Settings.PerformanceCap.ToString(),
                ["购买次数"] = Settings.PurchaseLimit.ToString(),
                ["免费刷新"] = Settings.FreeRerolls.ToString(),
                ["兑换上限"] = Settings.ExchangeLimit.ToString(),
                ["定向升级间隔"] = Settings.DirectedInterval.ToString(),
                ["冻结秒数"] = Settings.FreezeDuration(Round).ToString(),
                ["禁用卡牌"] = string.Join("、", _disabled.Order(StringComparer.Ordinal))
            }
        };
    }

    internal IReadOnlyList<HonorOffer> HonorCandidates()
    {
        lock (_gate)
        {
            return _players.Values.Where(player => player.Honors.Rounds > 0)
                .SelectMany(player => player.Honors.Candidates(player.Id)).ToArray();
        }
    }
}
