using CaorenCup.Contracts;

namespace CaorenCup.Gamemodes.Random;

public sealed record BuffDefinition(string Key, string DisplayId, string Name, string Category,
    string SimpleDescription, string DetailedDescription, int MaxLevel, int Cost = 1)
{
    public sealed record Description(string Simple, string Detailed, string Standard = "");
    public IReadOnlyList<Description> LevelDescriptions { get; init; } = [];
    public string? SecondaryCategory { get; init; }
    public string Quality { get; init; } = "D";
    public string Scope { get; init; } = "个人";
    public bool Active { get; init; }
    public bool Repeatable { get; init; }
    public double DrawWeight { get; init; } = 1;

    public RandomBuffView View(int level)
    {
        var description = level > 0 && level <= LevelDescriptions.Count ? LevelDescriptions[level - 1] : null;
        if (description is null && Repeatable && level > 0 && LevelDescriptions.Count > 0)
            description = LevelDescriptions[^1];
        return new(Key, DisplayId, Name, Quality, Category,
            description?.Simple ?? SimpleDescription, description?.Detailed ?? DetailedDescription, level,
            Repeatable ? Math.Max(1, level) : MaxLevel, Cost)
            { Scope = Scope, Active = Active, SecondaryCategory = SecondaryCategory, NumericDescription = description?.Standard ?? "" };
    }
}

/// <summary>对局状态、原子交易及只读快照。引擎实体由适配层管理。</summary>
public sealed partial class RandomMatch
{
    internal RandomEconomySettings Settings { get; private set; } = RandomCatalog.Economy;

    private sealed class Player
    {
        public Dictionary<string,int[]>? OpeningBuild;
        public string?[]? OpeningSlots;
        public List<string> Journal { get; } = [];
        public string Id = "";
        public int Coupons, Round, PurchaseLimit;
        public long Revision;
        public bool Skipped;
        public HashSet<string> PurchasedCards { get; } = new(StringComparer.Ordinal);
        public int PurchasesRemaining => Skipped ? 0 : PurchaseLimit - PurchasedCards.Count;
        public int Rerolls, Exchanges;
        public RandomBaseLevels BaseLevels;
        public string? PendingActiveKey;
        public string?[] ActiveSlots { get; } = new string?[3];
        public int Team, PerformanceCoupons, ExtraJumpsUsed;
        public string Locked = "";
        public HashSet<string> RewardEvents { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> Growth { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> Levels { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, Dictionary<int, int>> PaidByLevel { get; } = new(StringComparer.Ordinal);
        public HashSet<string> Used { get; } = new(StringComparer.Ordinal);
        public string[] Offers = [];
        public string[] LastPage = [];
        public string[] PageStart = [];
        public int GoldMisses;
        public bool DirectedUsed;
        // This honor is timed across combat rounds, including a sale and later repurchase.
        public double ChickenSeconds;
        public bool ChickenClockFinished;
        public HashSet<string> Sold { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, Receipt> Receipts { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> Refills { get; } = new(StringComparer.Ordinal);
        public int OpeningBalance, Grant;
        public long Spent, Refunded;
        public Dictionary<string, long> Events { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, long> RoundStats { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, long> Invested { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, Departed> Departures { get; } = new(StringComparer.Ordinal);
        public RandomHonorLedger Honors { get; } = new();
        public List<(double Chance, bool Gold)> Draws { get; } = [];
    }
    private readonly object _gate = new();
    private readonly Dictionary<string, Player> _players = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RandomPlayerIdentity> _identities = new(StringComparer.Ordinal);
    private readonly IReadOnlyList<BuffDefinition> _cards;
    private readonly Dictionary<string, BuffDefinition>? _levelCards;
    private readonly Action<string[]> _shuffle;
    private readonly Func<double> _roll;
    private readonly int? _incomeOverride;
    private int RoundIncome => _incomeOverride ?? Settings.RoundCoupons;
    private readonly string[] _initialDisabled;
    private readonly HashSet<string> _disabled;
    private long _revision;
    private readonly RoundJournal _journal = new();
    public RoundIdentity RoundId { get { lock (_gate) return _journal.Current; } }

    public bool RecordCombat(RoundEventId origin, string owner, string target, int amount)
    {
        lock (_gate)
        {
            if (origin.Kind is not (RoundEventKind.Kill or RoundEventKind.Damage) || amount <= 0 ||
                !_journal.TryRecord(origin, new(owner, amount, target))) return false;
            Record(owner, origin.Kind == RoundEventKind.Kill ? "kill" : "damage", amount);
            return true;
        }
    }

    public RoundEntry? Entry(RoundEventId id)
    {
        lock (_gate) return _journal.TryGet(id, out var entry) ? entry : null;
    }

    private void RecordTrade(Player player, RoundEventKind kind, int amount, string target)
    {
        // The accepted menu revision is unique, even across an active-slot replacement.
        _journal.TryRecord(new(_journal.Current, kind, player.Revision), new(player.Id, amount, target));
    }
    public int Round { get; private set; }
    public bool Running { get; private set; }
    public bool RoundOpen { get; private set; }
    public bool Trading { get; private set; }

    public bool EndFreeze()
    {
        lock (_gate)
        {
            if (!Running || !RoundOpen || !Trading) return false;
            Trading = false;
            CancelActiveChoices();
            foreach (var player in _players.Values)
            {
                if (MatchJournal.Enabled && player.Round == Round)
                {
                    player.OpeningBuild = new(StringComparer.Ordinal);
                    foreach (var card in _cards)
                    {
                        int level = Level(player, card);
                        if (level > 0) player.OpeningBuild[card.Key] = [level, player.Growth.GetValueOrDefault(card.Key)];
                    }
                    player.OpeningSlots = player.ActiveSlots.ToArray();
                }
                player.Receipts.Clear();
                player.Refills.Clear();
                player.Revision = ++_revision;
            }
            return true;
        }
    }
    public RandomMatch(IReadOnlyList<BuffDefinition>? cards = null, Action<string[]>? shuffle = null,
        Func<double>? roll = null, int? roundCoupons = null, IEnumerable<string>? disabled = null)
    {
        _cards = cards ?? RandomCatalog.Cards;
        // Only the built-in catalog guarantees immutable, unique keys.
        if (cards is null) _levelCards = _cards.ToDictionary(card => card.Key, StringComparer.Ordinal);
        _shuffle = shuffle ?? (items => System.Random.Shared.Shuffle(items));
        _roll = roll ?? System.Random.Shared.NextDouble;
        _incomeOverride = roundCoupons;
        _initialDisabled = disabled?.ToArray() ?? [];
        _disabled = new(_initialDisabled, StringComparer.Ordinal);
    }
    public void Start() => Start(null);

    internal void Start(string? matchId, RandomCustomRules? rules = null)
    {
        lock (_gate)
        {
            ClearMatch();
            if (rules is not null)
            {
                Settings = rules.Economy;
                _disabled.UnionWith(rules.Disabled);
            }
            _journal.Start(matchId);
            Round = 0;
            RoundOpen = Trading = false;
            Running = true;
            _revision++;
        }
    }
    public void Stop() { lock (_gate) { Running = RoundOpen = Trading = false; _journal.Stop(); ClearMatch(); Round = 0; _revision++; } }
    public void ObservePlayer(RandomPlayerIdentity identity)
    {
        lock (_gate)
        {
            if (!Running || string.IsNullOrWhiteSpace(identity.SteamId)) return;
            _identities[identity.SteamId] = identity;
            // A reconnect can first report unassigned or spectator. Updating the name
            // is safe; dealing a hand here would also count a non-participating round.
            if (RoundOpen && identity.Team is 2 or 3 && _players.TryGetValue(identity.SteamId, out var player))
            {
                var team = LogicalTeam(identity.Team);
                var changed = player.Team != team;
                player.Team = team;
                if (player.Round != Round) PrepareRound(player);
                else if (changed)
                {
                    SyncTeamSlots(player);
                    RemoveSpentBlackHole(player);
                    ReconcileOffers(player);
                    player.Revision = ++_revision;
                }
            }
        }
    }
    public RandomAdminView AdminSnapshot(IEnumerable<RandomPlayerIdentity> connectedHumans)
    {
        lock (_gate)
        {
            // Only local projection collections are allocated. In particular, do not
            // use Get, View, PrepareRound or Draw here, even for a newly joined player.
            var online = connectedHumans.Where(identity => !string.IsNullOrWhiteSpace(identity.SteamId))
                .GroupBy(identity => identity.SteamId, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Last(), StringComparer.Ordinal);
            var rows = online.Keys.Concat(_players.Keys).Distinct(StringComparer.Ordinal)
                .OrderBy(id => id, StringComparer.Ordinal).Select(id =>
                {
                    var connected = online.TryGetValue(id, out var identity);
                    identity ??= _identities.GetValueOrDefault(id) ?? new RandomPlayerIdentity(id, id, 0);
                    _players.TryGetValue(id, out var player);
                    var currentRound = player is not null && player.Round == Round;
                    var owned = player is null ? Array.Empty<RandomBuffView>() : Owned(player);
                    return new RandomAdminPlayerView(id, identity.Name, identity.Team, connected,
                        Running && player is not null && identity.Team is 2 or 3, player?.Coupons ?? 0,
                        currentRound && player!.PurchasedCards.Count > 0, currentRound && player!.Rerolls > 0, currentRound && player!.Exchanges > 0,
                        Array.AsReadOnly(owned)) { IsBot = identity.IsBot, Revision = player?.Revision ?? 0,
                            PerformanceCoupons = currentRound ? player!.PerformanceCoupons : 0,
                            PurchasesThisRound = currentRound ? player!.PurchasedCards.Count : 0,
                            RerollsThisRound = currentRound ? player!.Rerolls : 0,
                            ExchangesThisRound = currentRound ? player!.Exchanges : 0 };
                }).ToArray();
            return new(Round, Running, Array.AsReadOnly(rows))
                { Catalog = _cards.Where(card => !_disabled.Contains(card.Key)).Select(card => card.View(1)).ToArray() };
        }
    }
    public bool BeginRound(int round, IEnumerable<string> present)
    {
        lock (_gate)
        {
            if (!Running || round <= Round || round > 24) return false;
            Round = round; RoundOpen = Trading = true;
            _journal.Begin(round);
            _planter = null;
            _bombResolved = false;
            LastReport = null;
            foreach (var token in _pending.Keys.ToArray()) Release(token);
            ApplyCardBans();
            foreach (var skill in _teamCasters.Values) skill.Caster = skill.Buyer;
            _uses.Clear();
            _pending.Clear();
            foreach (var id in present.Distinct(StringComparer.Ordinal))
            {
                if (_players.TryGetValue(id, out var current) && _identities.TryGetValue(id, out var identity) && identity.Team is 2 or 3)
                    current.Team = LogicalTeam(identity.Team);
                var p = Get(id);
                p.Grant = ChangeCoupons(p, RoundIncome);
                p.Revision = ++_revision;
            }
            return true;
        }
    }
    public bool EndRound(int round, int winningSide = 0)
    {
        lock (_gate)
        {
            if (!Running || !RoundOpen || round != Round) return false;
            CloseStatements();
            if (!Trading) SealReport(winningSide);
            SettleWagers(winningSide);
            foreach (var player in _players.Values)
            {
                Archive(player, RandomCatalog.OldEra, "已过期");
                Archive(player, RandomCatalog.HalfLife, "已过期");
                player.Levels.Remove(RandomCatalog.OldEra);
                player.Levels.Remove(RandomCatalog.HalfLife);
                player.PaidByLevel.Remove(RandomCatalog.OldEra);
                player.PaidByLevel.Remove(RandomCatalog.HalfLife);
            }
            RoundOpen = Trading = false;
            _journal.End();
            CancelActiveChoices();
            foreach (var token in _pending.Keys.ToArray()) Release(token);
            foreach (var p in _players.Values) p.Revision = ++_revision;
            return true;
        }
    }
    private Player Get(string id)
    {
        if (!_players.TryGetValue(id, out var p))
        {
            p = new Player { Id = id, Revision = ++_revision, PurchaseLimit = Settings.PurchaseLimit };
            if (_identities.TryGetValue(id, out var identity) && identity.Team is 2 or 3)
                p.Team = LogicalTeam(identity.Team);
            _players[id] = p;
        }
        PrepareRound(p); return p;
    }
    private void PrepareRound(Player p)
    {
        if (p.Round == Round) return;
        p.Round = Round; p.Rerolls = p.Exchanges = 0; p.Used.Clear();
        p.RoundStats.Clear();
        p.Journal.Clear();
        p.OpeningBuild = null;
        p.OpeningSlots = null;
        p.Draws.Clear();
        p.OpeningBalance = p.Coupons;
        p.Spent = p.Refunded = p.Grant = 0;
        p.DirectedUsed = false;
        p.Sold.Clear();
        p.Receipts.Clear();
        p.Refills.Clear();
        p.PurchasedCards.Clear();
        SyncTeamSlots(p);
        RemoveSpentBlackHole(p);
        p.Skipped = false;
        p.PendingActiveKey = null;
        p.PerformanceCoupons = 0;
        p.ExtraJumpsUsed = 0;
        foreach (var card in _cards.Where(card => Level(p, card) > 0)) Use(UsageOwner(p.Id, card), card.Key);
        p.RewardEvents.Clear();
        if (!Eligible(p).Any(card => card.Key == p.Locked)) p.Locked = "";
        p.PageStart = p.Offers = Trading ? NewOffers(p) : [];
        p.Revision = ++_revision;
    }
    private IEnumerable<BuffDefinition> Eligible(Player p) => _cards.Where(card => !p.PurchasedCards.Contains(card.Key) && !p.Sold.Contains(card.Key) && CanImprove(p, card));
    private bool CanTrade(bool window) => Running && RoundOpen && Trading && Round is >= 1 and <= 24 && window;
    private int RerollPrice(Player p) => Math.Max(0, p.Rerolls + 1 - Settings.FreeRerolls);
    private int ExchangePrice(Player p) => Settings.ExchangeMoneyStep * (p.Exchanges + 1);
    private bool CanRoll(Player p, bool window) => CanDraft(p, window) && p.Coupons >= RerollPrice(p) &&
        p.Offers.Any(key => key != p.Locked) &&
        Eligible(p).Count(c => !p.Offers.Contains(c.Key)) >= p.Offers.Count(key => key != p.Locked);
    public RandomPlayerView? View(string id, bool window, bool freeze = true)
    {
        lock (_gate)
        {
            if (!Running) return null;
            var p = Get(id); var trade = CanTrade(window) && p.PendingActiveKey is null;
            var draft = CanDraft(p, window);
            var status = Round == 0 ? "等待首回合" : !RoundOpen ? (Round >= 24 ? "对局已结束" : "回合已结束") :
                !window || !Trading ? "强化交易已结束" : p.Skipped ? "本回合已结束选牌" : p.PurchasesRemaining == 0 ? $"本回合已选满 {Settings.PurchaseLimit} 张" :
                p.PendingActiveKey is not null ? "请选择要弃掉的主动强化" : p.Offers.Length == 0 ? "没有符合条件的候选" : $"本回合还可选 {p.PurchasesRemaining} 张";
            return new(p.Revision, Round, p.Coupons, draft && p.Offers.Any(k => CanPay(p, OfferPrice(p, Card(k)))),
                CanRoll(p, window), trade && p.Exchanges < Settings.ExchangeLimit && p.Coupons < int.MaxValue, status,
                Trading ? p.Offers.Select(k => OfferView(p, Card(k))).ToArray() : [], Owned(p, includeSaleQuote: Trading))
            {
                ExchangesUsed = p.Exchanges, ExchangeLimit = Settings.ExchangeLimit,
                CanReorder = trade && freeze, DirectedRound = Settings.IsDirected(Round), DirectedUsed = p.DirectedUsed,
                DirectedOffers = draft && freeze && Settings.IsDirected(Round) && !p.DirectedUsed
                    ? _cards.Where(card => CanDirect(p, card)).Select(card => OfferView(p, card, directed: true)).ToArray() : [],
                Undoable = trade && freeze ? p.Receipts.OrderBy(pair => pair.Value.Event.Sequence).Select(pair => pair.Key).ToArray() : [],
                LockedKey = p.Locked, PerformanceCoupons = p.PerformanceCoupons, CanLock = draft, CanSkip = draft,
                PurchasesRemaining = p.PurchasesRemaining,
                PendingActiveCard = p.PendingActiveKey is { } key ? OfferView(p, Card(key)) : null,
                ActiveBindings = ActiveBindings(p),
                RerollCost = RerollPrice(p), ExchangeCost = ExchangePrice(p),
                CanUpgradeBase = trade, BaseLevels = p.BaseLevels
            };
        }
    }
    private BuffDefinition Card(string key) => _cards.Single(c => c.Key == key);
    private static GameModeResult Stale() => GameModeResult.Fail("页面已更新，请重新选择。");
    public GameModeResult Purchase(string id, string key, long revision, bool window, bool allowReplacement = true)
    {
        lock (_gate)
        {
            if (!Running) return GameModeResult.Fail("随机乱斗未运行。");
            var p = Get(id); if (revision != p.Revision) return Stale();
            if (!CanDraft(p, window)) return GameModeResult.Fail("当前不能购买强化。");
            if (!p.Offers.Contains(key) || p.PurchasedCards.Contains(key)) return GameModeResult.Fail("这张BUFF不在当前候选中。");
            var c = Card(key); var level = Level(p, c);
            if (c.Scope == "团队" && p.Team is not (2 or 3)) return GameModeResult.Fail("团队强化需要加入队伍。");
            if (!CanImprove(p, c) || !CanPay(p, OfferPrice(p, c)))
                return GameModeResult.Fail("强化券余额不满足交易条件，或BUFF已满级。");
            if (c.Active && level == 0 && p.ActiveSlots.All(slot => slot is not null))
            {
                if (p.ActiveSlots.All(slot => Card(slot!).Scope == "团队"))
                    return GameModeResult.Fail("团队技能无法个人替换。");
                if (!allowReplacement) return GameModeResult.Fail("请在回合冻结期间替换主动强化。");
                p.PendingActiveKey = key;
                p.Revision = ++_revision;
                return new GameModeResult(false, "请选择要弃掉的主动强化。") { Pending = true };
            }
            return CommitPurchase(p, c, level + 1);
        }
    }
    public GameModeResult Reroll(string id, long revision, bool window)
    {
        lock (_gate)
        {
            if (!Running) return GameModeResult.Fail("随机乱斗未运行。");
            var p = Get(id); if (revision != p.Revision) return Stale();
            if (!CanDraft(p, window)) return GameModeResult.Fail("当前不能重抽。");
            var price = RerollPrice(p);
            if (p.Coupons < price) return GameModeResult.Fail($"强化券不足：需要 {price} 张，目前有 {p.Coupons} 张。");
            if (!CanRoll(p, window)) return GameModeResult.Fail("没有足够的新候选，未扣除强化券。");
            var freeCount = p.Offers.Count(key => key != p.Locked);
            var samples = new List<DrawSample>(freeCount);
            var fresh = Draw(Eligible(p).Where(c => !p.Offers.Contains(c.Key)), freeCount, p.LastPage, samples: samples);
            if (fresh.Length != freeCount) return GameModeResult.Fail("新候选不足，未扣除强化券。");
            ObserveDraws(p, samples, manual: true);
            p.LastPage = p.Offers;
            p.Refills.Clear();
            var next = 0;
            p.PageStart = p.Offers = p.Offers.Select(key => key == p.Locked ? key : fresh[next++]).ToArray();
            RecordTrade(p, RoundEventKind.Reroll, price, "coupons");
            Tally(p.Id, "rerollCost", price);
            p.Journal.Add($"刷新 -{price}");
            p.Spent += price;
            p.Coupons -= price; p.Rerolls++; p.Revision = ++_revision;
            return GameModeResult.Ok(price == 0 ? "已免费重抽。" : $"已花费{price}张强化券重抽。");
        }
    }
    public GameModeResult Exchange(string id, long revision, bool window, Func<int, bool> debit)
    {
        lock (_gate)
        {
            if (!Running) return GameModeResult.Fail("随机乱斗未运行。");
            var p = Get(id); if (revision != p.Revision) return Stale();
            if (!CanTrade(window) || p.PendingActiveKey is not null) return GameModeResult.Fail("当前不能兑换。");
            if (p.Exchanges >= Settings.ExchangeLimit) return GameModeResult.Fail("本回合换券次数已用完。");
            if (p.Coupons == int.MaxValue) return GameModeResult.Fail("强化券已满。");
            var price = ExchangePrice(p);
            if (!debit(price)) return GameModeResult.Fail($"金钱不足：兑换需要 ${price}，未扣款。");
            RecordTrade(p, RoundEventKind.Exchange, price, "money");
            Tally(p.Id, "exchangeMoney", price);
            p.Journal.Add("兑换 +1");
            ChangeCoupons(p, 1); p.Exchanges++; p.Revision = ++_revision;
            return GameModeResult.Ok($"已花费${price}兑换1张强化券。");
        }
    }
    public RandomBaseLevels BaseLevels(string id)
    {
        lock (_gate) return _players.TryGetValue(id, out var player) ? player.BaseLevels : default;
    }

    public GameModeResult UpgradeBase(string id, RandomBaseStat stat, long revision, bool window)
    {
        lock (_gate)
        {
            if (!CanTrade(window)) return GameModeResult.Fail("当前不能购买基础强化。");
            if (!Enum.IsDefined(stat)) return GameModeResult.Fail("未找到该基础强化。");
            var player = Get(id);
            if (revision != player.Revision) return Stale();
            if (player.PendingActiveKey is not null) return GameModeResult.Fail("请先结束当前强化替换。");
            var levels = player.BaseLevels;
            var price = levels.Level(stat) + 1;
            if (player.Coupons < price) return GameModeResult.Fail("强化券不足。");
            player.BaseLevels = stat switch
            {
                RandomBaseStat.Speed => levels with { Speed = price },
                RandomBaseStat.Health => levels with { Health = price },
                _ => levels with { Damage = price }
            };
            RecordTrade(player, RoundEventKind.BaseUpgrade, price, stat.ToString());
            Tally(id, "baseUpgrade");
            Tally(id, "baseCost", price);
            player.Journal.Add($"基础强化 {stat switch { RandomBaseStat.Speed => "移速", RandomBaseStat.Health => "生命", _ => "伤害" }} -{price}");
            player.Spent += price;
            player.Coupons -= price;
            player.Revision = ++_revision;
            return GameModeResult.Ok("已购买基础强化。");
        }
    }
    private int Consume(string id, string key)
    {
        if (!Running || !RoundOpen || Round < 1) return 0;
        var level = Level(id, key);
        return level > 0 && TryUse(id, key, 1, 0, 0) ? level : 0;
    }
    public (int Health, int Armor) ReloadRecovery(string id, bool effectiveNativeReload)
    {
        lock (_gate)
        {
            if (!effectiveNativeReload || !Running || !RoundOpen || Round < 1) return default;
            return Level(id, RandomCatalog.Reload) switch
            {
                1 => (0, 15),
                2 => (10, 100),
                3 => (20, 100),
                _ => default
            };
        }
    }
    public int HealAfterDamage(string id, int health, int maxHealth, bool nativeEnemyDamage)
    {
        lock (_gate) { var l = nativeEnemyDamage && maxHealth > 0 && health is > 0 and < 50 ? Consume(id, RandomCatalog.Medkit) : 0;
            return l == 0 ? health : Math.Max(health, Math.Min(maxHealth, health + 10 + 5 * l)); }
    }
    public bool GhostOnDeath(string id, bool nativeEnemyKill)
    { lock (_gate) return nativeEnemyKill && Consume(id, RandomCatalog.Ghost) > 0; }
    public void Record(string id, string kind, int amount = 1)
    {
        lock (_gate)
        {
            if (!Running || !RoundOpen || amount <= 0) return;
            var p = Get(id);
            p.Events[kind] = p.Events.GetValueOrDefault(kind) + amount;
            Tally(id, kind, amount);
        }
    }
}

/// <summary>换弹开始事件与同一武器的真实弹药转移同时成立；中断/切枪废弃观察。</summary>
public sealed class ReloadObservation(int clip, int reserve)
{
    private int _clip = clip, _reserve = reserve;
    private bool _seenReload;
    public bool Finished { get; private set; }
    public bool Observe(int clip, int reserve, bool reloading)
    {
        var moved = clip - _clip;
        var effective = !Finished && (_seenReload || reloading) && moved > 0 && _reserve - reserve == moved;
        Finished |= _seenReload && !reloading;
        _seenReload |= reloading;
        _clip = clip; _reserve = reserve;
        return effective;
    }
}
