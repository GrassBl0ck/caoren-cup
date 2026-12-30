using System.Text.RegularExpressions;

namespace Caoren.AbilityMode;

public enum AbilityRuntimeLifecycle { Armed, Running, Stopped }
public enum AbilityReleaseModel { A, B, C }
public enum ChargeReason { Kill, Death, RoundWin, RoundLoss, Purchase, Test }
public enum RoundOutcome { TeamAWin, TeamBWin, Draw, Restarted, AdminCancelled }

public sealed record AbilityDefinition(
    string Id,
    string Name,
    int ChargeCap,
    AbilityReleaseModel ReleaseModel,
    int FixedCost = 0,
    int MinimumCharge = 0,
    bool AllowsEmptyCast = false,
    Func<int, string>? CModelPreview = null)
{
    public string ChargeRule => ReleaseModel switch
    {
        AbilityReleaseModel.A => $"充满 {ChargeCap} 点时可用，发动后消耗全部充能。",
        AbilityReleaseModel.B => $"每次发动消耗 {FixedCost} 点充能。",
        _ => $"至少 {MinimumCharge} 点可用，发动后消耗当前全部充能。"
    };

    public string ActiveDescription => Id switch
    {
        "medic" => "充满后恢复全部存活队友的生命。",
        "berserker" => "消耗全部充能，在本回合获得无限弹药和射速提升。",
        "assassin" => "充满后获得 短时间完全隐身。",
        "tank" => "消耗充能暂时移除自身惩罚并强化正面减伤。",
        "istaru" => "充满后将全体玩家回溯到 15 秒前的状态。",
        "capitalist" => "消耗全部充能，按当前充能比例掠夺敌方金钱。",
        "balance" => "充满后将所有存活敌人的基础生命调为自身当前生命。",
        "glass_cannon" => "消耗充能进入死亡爆炸准备状态。",
        "utility_specialist" => "发动后 10 秒内返还成功投出的道具。",
        "commander" => "消耗充能显示所有存活敌人的姓名与距离。",
        "sky_courier" => "充满后准备传送至自己诱饵弹的落点。",
        "snow_golem" => "消耗全部充能，暂时恢复枪械伤害并保留击飞。",
        "witch" => "充满后对附近中毒敌人造成真实伤害并加深中毒。",
        _ => Name
    };
}

public sealed class AbilityDefinitionCatalog
{
    private readonly Dictionary<string, AbilityDefinition> _definitions;

    private AbilityDefinitionCatalog(IEnumerable<AbilityDefinition> definitions)
    {
        _definitions = definitions.ToDictionary(item => item.Id, StringComparer.Ordinal);
        if (_definitions.Count == 0 || _definitions.Values.Any(item => item.ChargeCap <= 0))
            throw new ArgumentException("职业目录必须包含充能上限为正数的职业。");
    }

    public static AbilityDefinitionCatalog CreateForRuntime(IEnumerable<AbilityDefinition> definitions) => new(definitions);

    public static AbilityDefinitionCatalog CreateProduction() => new([
        new("medic", "医师", 12, AbilityReleaseModel.A, AllowsEmptyCast: true),
        new("berserker", "狂战士", 12, AbilityReleaseModel.C, MinimumCharge: 8,
            CModelPreview: charge => charge < 8 ? "最低 8 点" : $"射速提高 {(charge >= 12 ? 30 : charge >= 10 ? 25 : 20)}%"),
        new("assassin", "刺客", 12, AbilityReleaseModel.A),
        new("tank", "坦克", 12, AbilityReleaseModel.B, FixedCost: 8),
        new("istaru", "伊斯塔露", 14, AbilityReleaseModel.A),
        new("capitalist", "资本家", 14, AbilityReleaseModel.C, MinimumCharge: 8,
            CModelPreview: charge => charge < 8 ? "最低 8 点" : $"掠夺 {20 + (Math.Min(14, charge) - 8) * 10d / 3d:0.#}%"),
        new("balance", "天平", 12, AbilityReleaseModel.A, AllowsEmptyCast: true),
        new("glass_cannon", "玻璃大炮", 14, AbilityReleaseModel.B, FixedCost: 10),
        new("utility_specialist", "道具手", 10, AbilityReleaseModel.A, AllowsEmptyCast: true),
        new("commander", "指挥官", 10, AbilityReleaseModel.B, FixedCost: 5, AllowsEmptyCast: true),
        new("sky_courier", "超级飞侠", 8, AbilityReleaseModel.A, AllowsEmptyCast: true),
        new("snow_golem", "雪傀儡", 12, AbilityReleaseModel.C, MinimumCharge: 6, AllowsEmptyCast: true,
            CModelPreview: charge => charge < 6 ? "最低 6 点" : $"持续 {SnowGolemRoleHandler.DurationSeconds(charge):0.#} 秒"),
        new("witch", "女巫", 10, AbilityReleaseModel.A, AllowsEmptyCast: true),
    ]);

    public IReadOnlyCollection<AbilityDefinition> All => _definitions.Values;

    public bool TryGet(string id, out AbilityDefinition definition) => _definitions.TryGetValue(id, out definition!);
    public AbilityDefinition Get(string id) => _definitions.TryGetValue(id, out var value)
        ? value
        : throw new KeyNotFoundException($"未知职业：{id}");
}

public sealed record AbilityRuntimeIdentity(string MatchId, int Revision, string ContentDigest, long RuntimeEpoch = 1);
public sealed record RuntimeOperationResult(bool Ok, string? Code = null, string? Message = null);
public sealed record RuntimeActivationResult(bool Activated, bool Duplicate = false, bool ReplacedPreviousMatch = false, string? Code = null);
public sealed record DeathSettlementResult(bool Counted);
public sealed record RoundSettlementResult(bool Counted);
public sealed record SeatSyncResult(
    bool Ok,
    IReadOnlyList<string> Added,
    IReadOnlyList<string> Removed,
    IReadOnlyList<string> Updated,
    string? Code = null);

public sealed class AbilitySeatState
{
    private readonly Dictionary<string, int> _purchases;

    public AbilitySeatState(AbilitySyncSeat source, AbilityDefinition definition)
        : this(source, definition, new(StringComparer.Ordinal)) { }

    internal AbilitySeatState(AbilitySyncSeat source, AbilityDefinition definition, Dictionary<string, int> purchases)
    {
        _purchases = purchases;
        SeatId = source.PlayerId;
        PlayerId = source.PlayerId;
        CurrentSteamId = source.SteamId;
        RosterTeam = source.RosterTeam;
        InitialSide = source.InitialSide;
        AbilityId = source.AbilityId;
        Definition = definition;
    }

    public string SeatId { get; }
    public string PlayerId { get; }
    public string CurrentSteamId { get; internal set; }
    public string RosterTeam { get; }
    public string InitialSide { get; }
    public string AbilityId { get; }
    public AbilityDefinition Definition { get; }
    public int Charge { get; private set; }
    public bool AbilityUsedThisRound { get; private set; }
    public bool ChargePurchasedThisRound { get; private set; }
    public bool IsConnected { get; internal set; } = true;
    public bool IsAlive { get; internal set; }
    public string? PendingSubstituteSteamId { get; internal set; }
    public int LifeSequence { get; internal set; }
    public string? CurrentLifeKey { get; internal set; }
    public Dictionary<string, string> CrossRoundState { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> RoundTemporaryState { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, DateTimeOffset> RecoverableUntil { get; } = new(StringComparer.Ordinal);

    internal void SetCharge(int value) => Charge = Math.Clamp(value, 0, Definition.ChargeCap);
    public void MarkAbilityUsed() => AbilityUsedThisRound = true;
    internal int PurchaseCount => _purchases.GetValueOrDefault(CurrentSteamId);
    internal static int ChargePrice(int previousPurchases) => checked(1000 + 500 * previousPurchases);
    public int NextChargePrice => ChargePrice(PurchaseCount);

    internal void RestorePurchaseCount(int count) => _purchases[CurrentSteamId] = count;

    public void MarkChargePurchased()
    {
        _purchases[CurrentSteamId] = PurchaseCount + 1;
        ChargePurchasedThisRound = true;
    }

    internal void UndoChargePurchase()
    {
        if (!ChargePurchasedThisRound) return;
        _purchases[CurrentSteamId]--;
        ChargePurchasedThisRound = false;
    }

    public string BeginLife(string roundKey)
    {
        LifeSequence++;
        CurrentLifeKey = $"{roundKey}:{SeatId}:{LifeSequence}";
        IsAlive = true;
        return CurrentLifeKey;
    }

    internal void ResetRoundState()
    {
        AbilityUsedThisRound = false;
        ChargePurchasedThisRound = false;
        RoundTemporaryState.Clear();
    }

    internal void RestorePerRoundFlags(bool abilityUsed, bool chargePurchased)
    {
        AbilityUsedThisRound = abilityUsed;
        ChargePurchasedThisRound = chargePurchased;
    }
}

public sealed class AbilityMatchState
{
    internal AbilityMatchState(AbilitySyncConfig config, AbilityDefinitionCatalog catalog)
    {
        MatchId = config.MatchId;
        Revision = config.Revision;
        CatalogVersion = config.CatalogVersion;
        ContentDigest = config.ContentDigest;
        Seats = config.Seats.ToDictionary(
            seat => seat.PlayerId,
            seat => new AbilitySeatState(seat, catalog.Get(seat.AbilityId), Purchases),
            StringComparer.Ordinal);
    }

    public string MatchId { get; }
    public int Revision { get; }
    public string CatalogVersion { get; }
    public string ContentDigest { get; }
    public long RuntimeEpoch { get; internal set; }
    public AbilityRuntimeLifecycle Lifecycle { get; internal set; } = AbilityRuntimeLifecycle.Armed;
    public string? CurrentRoundKey { get; internal set; }
    public Dictionary<string, AbilitySeatState> Seats { get; }
    // Prices belong to a participant, not the seat a substitute happens to occupy.
    internal Dictionary<string, int> Purchases { get; } = new(StringComparer.Ordinal);
    internal HashSet<string> SettledLives { get; } = new(StringComparer.Ordinal);
    internal HashSet<string> SettledRounds { get; } = new(StringComparer.Ordinal);
}

public sealed class ChargeService
{
    public int Add(AbilitySeatState seat, int amount, ChargeReason reason)
    {
        if (amount <= 0) return 0;
        var previous = seat.Charge;
        seat.SetCharge(previous + amount);
        return seat.Charge - previous;
    }

    public bool CanSpend(AbilitySeatState seat, int amount) => amount >= 0 && seat.Charge >= amount;

    public bool TrySpend(AbilitySeatState seat, int amount)
    {
        if (!CanSpend(seat, amount)) return false;
        seat.SetCharge(seat.Charge - amount);
        return true;
    }

    internal void Restore(AbilitySeatState seat, int charge) => seat.SetCharge(charge);
}

public sealed class AbilityMatchRuntime(AbilityDefinitionCatalog catalog)
{
    private static readonly Regex DigestRegex = new("^[a-f0-9]{64}$", RegexOptions.CultureInvariant);
    public AbilityMatchState? State { get; private set; }
    public ChargeService Charges { get; } = new();
    internal event Action? BeforeRoundChange;

    internal void Restore(AbilityMatchState state) => State = state;
    public void RestoreForHotReload(AbilityMatchState state) => Restore(state);

    public RuntimeActivationResult ApplyConfirmed(AbilitySyncConfig config)
    {
        if (!config.AbilityModeEnabled || config.Revision <= 0 || string.IsNullOrWhiteSpace(config.MatchId)
            || !DigestRegex.IsMatch(config.ContentDigest) || config.Seats.Count == 0
            || config.Seats.Any(seat => !catalog.TryGet(seat.AbilityId, out _)))
        {
            return new(false, Code: "CONFIG_NOT_CONFIRMED");
        }

        if (State is not null
            && State.MatchId == config.MatchId
            && State.Revision == config.Revision
            && State.ContentDigest == config.ContentDigest)
        {
            return new(true, Duplicate: true);
        }

        var replacedPreviousMatch = State is not null && State.MatchId != config.MatchId;
        State = new AbilityMatchState(config, catalog);
        return new(true, ReplacedPreviousMatch: replacedPreviousMatch);
    }

    public RuntimeOperationResult Start(AbilityRuntimeIdentity identity)
    {
        if (State is null) return new(false, "NO_CONFIRMED_CONFIG", "当前没有已确认的异能配置。");
        if (identity.RuntimeEpoch <= 0
            || State.MatchId != identity.MatchId
            || State.Revision != identity.Revision
            || State.ContentDigest != identity.ContentDigest
            || State.RuntimeEpoch != 0 && State.RuntimeEpoch != identity.RuntimeEpoch)
            return new(false, "IDENTITY_MISMATCH", "运行时身份与已确认配置不一致。");
        State.RuntimeEpoch = identity.RuntimeEpoch;
        State.Lifecycle = AbilityRuntimeLifecycle.Running;
        return new(true);
    }

    public void Stop()
    {
        if (State is not null) State.Lifecycle = AbilityRuntimeLifecycle.Stopped;
        State = null;
    }

    public bool Disconnect(string steamId)
    {
        var seat = FindBySteamId(steamId);
        if (seat is null) return false;
        seat.IsConnected = false;
        return true;
    }

    public bool Reconnect(string steamId)
    {
        var seat = FindBySteamId(steamId);
        if (seat is null) return false;
        seat.IsConnected = true;
        return true;
    }

    public RuntimeOperationResult QueueSubstitution(string seatId, string newSteamId)
    {
        if (State?.Lifecycle != AbilityRuntimeLifecycle.Running) return new(false, "RUNTIME_NOT_RUNNING");
        if (!AbilityIdentity.IsValidSeatKey(newSteamId)) return new(false, "INVALID_STEAM_ID");
        if (!State.Seats.TryGetValue(seatId, out var seat)) return new(false, "SEAT_NOT_FOUND");
        if (State.Seats.Values.Any(item => item.CurrentSteamId == newSteamId || item.PendingSubstituteSteamId == newSteamId))
            return new(false, "STEAM_ID_IN_USE");
        seat.PendingSubstituteSteamId = newSteamId;
        return new(true);
    }

    public RuntimeOperationResult BeginRound(string roundKey)
    {
        if (State?.Lifecycle != AbilityRuntimeLifecycle.Running) return new(false, "RUNTIME_NOT_RUNNING");
        if (string.IsNullOrWhiteSpace(roundKey)) return new(false, "ROUND_KEY_REQUIRED");
        if (State.CurrentRoundKey == roundKey) return new(true, "DUPLICATE_ROUND");
        if (State.SettledRounds.Contains(roundKey)) return new(false, "STALE_ROUND");
        if (State.CurrentRoundKey is { } previous)
        {
            BeforeRoundChange?.Invoke();
            // A missing round_end must not let a delayed start reopen the old buy window.
            State.SettledRounds.Add(previous);
        }
        State.CurrentRoundKey = roundKey;
        foreach (var seat in State.Seats.Values)
        {
            seat.ResetRoundState();
            if (seat.PendingSubstituteSteamId is not { } replacement) continue;
            if (seat.CurrentLifeKey is { } previousLife) State.SettledLives.Add(previousLife);
            seat.CurrentLifeKey = null;
            seat.CurrentSteamId = replacement;
            seat.PendingSubstituteSteamId = null;
            seat.IsConnected = false;
            seat.IsAlive = false;
        }
        return new(true);
    }

    public DeathSettlementResult RecordDeath(string lifeKey, string victimSeatId, string? attackerSeatId)
    {
        if (State?.Lifecycle != AbilityRuntimeLifecycle.Running || string.IsNullOrWhiteSpace(lifeKey)
            || State.CurrentRoundKey is not { } round || State.SettledRounds.Contains(round)
            || !State.Seats.TryGetValue(victimSeatId, out var victim)
            || victim.CurrentLifeKey is { } current && current != lifeKey
            || !State.SettledLives.Add(lifeKey))
            return new(false);

        victim.IsAlive = false;
        Charges.Add(victim, 2, ChargeReason.Death);
        if (attackerSeatId is not null
            && attackerSeatId != victimSeatId
            && State.Seats.TryGetValue(attackerSeatId, out var attacker)
            && attacker.RosterTeam != victim.RosterTeam)
        {
            Charges.Add(attacker, 2, ChargeReason.Kill);
        }
        return new(true);
    }

    public RoundSettlementResult CompleteRound(string roundKey, RoundOutcome outcome)
    {
        if (State?.Lifecycle != AbilityRuntimeLifecycle.Running || string.IsNullOrWhiteSpace(roundKey)
            || State.CurrentRoundKey != roundKey || !State.SettledRounds.Add(roundKey)) return new(false);
        if (outcome is not (RoundOutcome.TeamAWin or RoundOutcome.TeamBWin)) return new(true);
        var winner = outcome == RoundOutcome.TeamAWin ? "A" : "B";
        foreach (var seat in State.Seats.Values)
            Charges.Add(seat, 1,
                seat.RosterTeam == winner ? ChargeReason.RoundWin : ChargeReason.RoundLoss);
        return new(true);
    }

    private AbilitySeatState? FindBySteamId(string steamId) =>
        State?.Seats.Values.FirstOrDefault(seat => seat.CurrentSteamId == steamId);

    /// <summary>
    /// 把运行中的席位对齐到期望列表：新增者从 0 充能起算，移除者直接出局，职业变更者重建状态但保留已积累充能。
    /// 只在 Running 阶段允许，避免在未开赛的对局里凭空造席位。
    /// </summary>
    public SeatSyncResult SynchronizeSeats(IEnumerable<AbilitySyncSeat> desired)
    {
        var added = new List<string>();
        var removed = new List<string>();
        var updated = new List<string>();
        if (State is not { Lifecycle: AbilityRuntimeLifecycle.Running } state)
            return new SeatSyncResult(false, added, removed, updated, "RUNTIME_NOT_RUNNING");

        var wanted = new Dictionary<string, AbilitySyncSeat>(StringComparer.Ordinal);
        foreach (var seat in desired)
        {
            if (string.IsNullOrWhiteSpace(seat.PlayerId)) return new SeatSyncResult(false, added, removed, updated, "EMPTY_SEAT_ID");
            if (!catalog.TryGet(seat.AbilityId, out _)) return new SeatSyncResult(false, added, removed, updated, "UNKNOWN_ABILITY");
            if (!wanted.TryAdd(seat.PlayerId, seat)) return new SeatSyncResult(false, added, removed, updated, "DUPLICATE_SEAT_ID");
        }

        foreach (var seatId in state.Seats.Keys.Where(id => !wanted.ContainsKey(id)).ToArray())
        {
            state.Seats.Remove(seatId);
            removed.Add(seatId);
        }

        foreach (var (seatId, source) in wanted)
        {
            var definition = catalog.Get(source.AbilityId);

            if (state.Seats.TryGetValue(seatId, out var existing))
            {
                if (existing.AbilityId == source.AbilityId && existing.RosterTeam == source.RosterTeam) continue;
                var replacement = new AbilitySeatState(source, definition, state.Purchases);
                replacement.SetCharge(Math.Min(existing.Charge, definition.ChargeCap));
                if (replacement.CurrentSteamId == existing.CurrentSteamId)
                    replacement.RestorePerRoundFlags(existing.AbilityUsedThisRound, existing.ChargePurchasedThisRound);
                state.Seats[seatId] = replacement;
                updated.Add(seatId);
                continue;
            }

            state.Seats[seatId] = new AbilitySeatState(source, definition, state.Purchases);
            added.Add(seatId);
        }

        return new SeatSyncResult(true, added, removed, updated);
    }
}
