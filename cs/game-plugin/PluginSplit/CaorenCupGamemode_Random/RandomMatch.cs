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
    private const int PurchasesPerRound = 2;

    private sealed class Player
    {
        public string Id = "";
        public int Coupons, Round;
        public long Revision;
        public bool Skipped;
        public HashSet<string> PurchasedCards { get; } = new(StringComparer.Ordinal);
        public int PurchasesRemaining => Skipped ? 0 : PurchasesPerRound - PurchasedCards.Count;
        public int Rerolls, Exchanges;
        public RandomBaseLevels BaseLevels;
        public string? PendingActiveKey;
        public int WagerRound;
        public float WagerDamageAdjustment;
        public string?[] ActiveSlots { get; } = new string?[3];
        public int Team, PerformanceCoupons, ExtraJumpsUsed;
        public string Locked = "";
        public HashSet<string> RewardEvents { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> Growth { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> Levels { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, Dictionary<int, int>> PaidByLevel { get; } = new(StringComparer.Ordinal);
        public HashSet<string> Used { get; } = new(StringComparer.Ordinal);
        public string[] Offers = [];
        public Dictionary<string, long> Events { get; } = new(StringComparer.Ordinal);
    }
    private readonly object _gate = new();
    private readonly Dictionary<string, Player> _players = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RandomPlayerIdentity> _identities = new(StringComparer.Ordinal);
    private readonly IReadOnlyList<BuffDefinition> _cards;
    private readonly Dictionary<string, BuffDefinition>? _levelCards;
    private readonly Action<string[]> _shuffle;
    private readonly Func<double> _roll;
    private readonly int _roundCoupons;
    private long _revision;
    public int Round { get; private set; }
    public bool Running { get; private set; }
    public bool RoundOpen { get; private set; }
    public RandomMatch(IReadOnlyList<BuffDefinition>? cards = null, Action<string[]>? shuffle = null,
        Func<double>? roll = null, int roundCoupons = 4)
    {
        _cards = cards ?? RandomCatalog.Cards;
        // Only the built-in catalog guarantees immutable, unique keys.
        if (cards is null) _levelCards = _cards.ToDictionary(card => card.Key, StringComparer.Ordinal);
        _shuffle = shuffle ?? (items => System.Random.Shared.Shuffle(items));
        _roll = roll ?? System.Random.Shared.NextDouble;
        _roundCoupons = roundCoupons;
    }
    public void Start() { lock (_gate) { ClearMatch(); Round = 0; RoundOpen = false; Running = true; _revision++; } }
    public void Stop() { lock (_gate) { Running = RoundOpen = false; ClearMatch(); Round = 0; _revision++; } }
    public void ObservePlayer(RandomPlayerIdentity identity)
    {
        lock (_gate)
        {
            if (!Running || string.IsNullOrWhiteSpace(identity.SteamId)) return;
            _identities[identity.SteamId] = identity;
            if (RoundOpen && _players.TryGetValue(identity.SteamId, out var player))
            {
                var team = identity.Team is 2 or 3 ? LogicalTeam(identity.Team) : player.Team;
                var changed = player.Team != team;
                player.Team = team;
                if (player.Round != Round) PrepareRound(player);
                else if (changed)
                {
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
                { Catalog = _cards.Select(card => card.View(1)).ToArray() };
        }
    }
    public bool BeginRound(int round, IEnumerable<string> present)
    {
        lock (_gate)
        {
            if (!Running || round <= Round || round > 24) return false;
            Round = round; RoundOpen = true;
            _sealedPlayer = null;
            foreach (var token in _pending.Keys.ToArray()) Release(token);
            _uses.Clear();
            _pending.Clear();
            foreach (var id in present.Distinct(StringComparer.Ordinal))
            {
                if (_players.TryGetValue(id, out var current) && _identities.TryGetValue(id, out var identity) && identity.Team is 2 or 3)
                    current.Team = LogicalTeam(identity.Team);
                var p = Get(id); PrepareRound(p); ChangeCoupons(p, _roundCoupons); p.Revision = ++_revision;
            }
            return true;
        }
    }
    public bool EndRound(int round, int winningSide = 0)
    {
        lock (_gate)
        {
            if (!Running || !RoundOpen || round != Round) return false;
            SettleWagers(winningSide);
            foreach (var player in _players.Values)
            {
                player.Levels.Remove(RandomCatalog.OldEra);
                player.Levels.Remove(RandomCatalog.HalfLife);
                player.PaidByLevel.Remove(RandomCatalog.OldEra);
                player.PaidByLevel.Remove(RandomCatalog.HalfLife);
            }
            _sealedPlayer = null;
            RoundOpen = false;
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
            p = new Player { Id = id, Revision = ++_revision };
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
        p.PurchasedCards.Clear();
        RemoveSpentBlackHole(p);
        p.Skipped = false;
        p.PendingActiveKey = null;
        p.PerformanceCoupons = 0;
        p.ExtraJumpsUsed = 0;
        foreach (var card in _cards.Where(card => Level(p, card) > 0)) Use(UsageOwner(p.Id, card), card.Key);
        p.RewardEvents.Clear();
        if (!Eligible(p).Any(card => card.Key == p.Locked)) p.Locked = "";
        p.Offers = NewOffers(p); p.Revision = ++_revision;
    }
    private IEnumerable<BuffDefinition> Eligible(Player p) => _cards.Where(card => !p.PurchasedCards.Contains(card.Key) && CanImprove(p, card));
    private string[] Draw(IEnumerable<BuffDefinition> candidates, int count)
    {
        var remaining = candidates.ToList();
        var result = new List<string>();
        var weights = QualityWeights(Round);
        while (remaining.Count > 0 && result.Count < count)
        {
            var groups = remaining.GroupBy(card => card.Quality)
                .Select(group => (Quality: group.Key, Cards: group.ToArray(), Weight: weights.GetValueOrDefault(group.Key)))
                .Where(group => group.Weight > 0).ToArray();
            var total = groups.Sum(group => group.Weight);
            if (total == 0) break;
            var roll = Math.Clamp(_roll(), 0, Math.BitDecrement(1d)) * total;
            var chosen = groups[^1];
            foreach (var group in groups)
            {
                roll -= group.Weight;
                if (roll < 0) { chosen = group; break; }
            }
            var selected = PickWithinQuality(chosen.Cards);
            result.Add(selected);
            remaining.RemoveAll(card => card.Key == selected);
        }
        return result.ToArray();
    }
    private bool CanTrade(bool window) => Running && RoundOpen && Round is >= 1 and <= 24 && window;
    private static int RerollPrice(Player p) => p.Rerolls;
    private static int ExchangePrice(Player p) => 500 * (p.Exchanges + 1);
    private bool CanRoll(Player p, bool window) => CanDraft(p, window) && p.Coupons >= RerollPrice(p) &&
        p.Offers.Any(key => key != p.Locked) &&
        Eligible(p).Count(c => !p.Offers.Contains(c.Key)) >= p.Offers.Count(key => key != p.Locked);
    public RandomPlayerView? View(string id, bool window)
    {
        lock (_gate)
        {
            if (!Running) return null;
            var p = Get(id); var trade = CanTrade(window) && p.PendingActiveKey is null;
            var draft = CanDraft(p, window);
            var status = Round == 0 ? "等待首回合" : !RoundOpen ? (Round >= 24 ? "对局已结束" : "回合已结束") :
                !window ? "购买时间已结束" : p.Skipped ? "本回合已结束选牌" : p.PurchasesRemaining == 0 ? "本回合已选满两张" :
                p.PendingActiveKey is not null ? "请选择要弃掉的主动强化" : p.Offers.Length == 0 ? "没有符合条件的候选" : $"本回合还可选 {p.PurchasesRemaining} 张";
            return new(p.Revision, Round, p.Coupons, draft && p.Offers.Any(k => CanPayForCard(p, Card(k))),
                CanRoll(p, window), trade, status,
                p.Offers.Select(k => OfferView(p, Card(k))).ToArray(), Owned(p, includeSaleQuote: true))
            {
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
            if (!CanImprove(p, c) || !CanPayForCard(p, c))
                return GameModeResult.Fail("强化券余额不满足交易条件，或BUFF已满级。");
            if (c.Active && level == 0 && p.ActiveSlots.All(slot => slot is not null))
            {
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
            var fresh = Draw(Eligible(p).Where(c => !p.Offers.Contains(c.Key)), freeCount);
            if (fresh.Length != freeCount) return GameModeResult.Fail("新候选不足，未扣除强化券。");
            var next = 0;
            p.Offers = p.Offers.Select(key => key == p.Locked ? key : fresh[next++]).ToArray();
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
            var price = ExchangePrice(p);
            if (!debit(price)) return GameModeResult.Fail($"金钱不足：兑换需要 ${price}，未扣款。");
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
    { lock (_gate) { if (!Running || !RoundOpen) return; var p = Get(id); p.Events[kind] = p.Events.GetValueOrDefault(kind) + Math.Max(0, amount); } }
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
