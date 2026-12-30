using System.Globalization;
using System.Numerics;

namespace Caoren.AbilityMode;

public sealed record AbilityRewindRound(string MatchId, int Revision, long Epoch, string RoundKey);
public sealed record AbilityRewindRole(int Charge, bool Purchased, bool Used, int LifeSequence, string? LifeKey,
    IReadOnlyDictionary<string, string> CrossRound, IReadOnlyDictionary<string, string> Temporary,
    IReadOnlyDictionary<string, TimeSpan> RemainingEffects, int PurchaseCount = 0);
public sealed record AbilityRewindPawn(int MaximumHealth, byte LifeState, int PlayerState, int Movement,
    int ActualMovement, int Solidity, bool TakesDamage, int RenderMode);
public sealed record AbilityRewindPlayer(string SeatId, string RoleId, bool Alive, Vector3 Position, Vector3 Angles, Vector3 Velocity,
    int Health, int Armor, bool Helmet, bool DefuseKit, int Money, AbilityRewindRole Role, uint? ActiveWeapon = null,
    AbilityRewindPawn? Pawn = null, string? ParticipantId = null);
public sealed record AbilityRewindWeapon(uint EntityId, string Item, string? OwnerSeatId, int Clip, int Reserve, bool IsC4 = false,
    int SecondaryClip = 0, IReadOnlyList<int>? Reserves = null, int? GrenadeUnits = null,
    Vector3? LoosePosition = null, Vector3? LooseAngles = null, Vector3? LooseVelocity = null);
public sealed record AbilityRewindKick(string LifeKey, string CasterSeatId, TimeSpan Age);
public sealed record AbilityRewindFrame(AbilityRewindRound Round, long GameplayMilliseconds, double RoundSecondsLeft,
    IReadOnlyList<AbilityRewindPlayer> Players, IReadOnlyList<AbilityRewindWeapon> CarriedWeapons,
    IReadOnlyList<string>? SettledLives = null, DateTimeOffset? CapturedAt = null, AbilityRewindWeapon? LooseBomb = null,
    IReadOnlyList<AbilityRewindKick>? SnowKicks = null)
{
    public IEnumerable<AbilityRewindWeapon> InventoryAndBomb() =>
        LooseBomb is { } bomb ? CarriedWeapons.Append(bomb) : CarriedWeapons;
}
public sealed record AbilityRewindPlayerPlan(AbilityRewindPlayer Desired, TimeSpan Protection);
public sealed record AbilityRewindWeaponPlan(AbilityRewindWeapon Desired, bool Recreate);
public sealed record AbilityRewindPlan(AbilityRewindRound Round, long TargetMilliseconds, double RoundSecondsLeft,
    IReadOnlyList<AbilityRewindPlayerPlan> Players, IReadOnlyList<AbilityRewindWeaponPlan> Weapons, IReadOnlyList<uint> RemoveWeapons,
    IReadOnlyList<string> SettledLives, IReadOnlyList<AbilityRewindKick> SnowKicks);

public static class AbilityRewindRules
{
    public const string ProtectionKey = "istaru.rewind.protection";
    public static readonly TimeSpan GracePeriod = TimeSpan.FromMilliseconds(750);

    public static (int RoundSeconds, int C4Seconds) RoundClock(bool isCounterTerrorist) =>
        isCounterTerrorist ? (80, 48) : (150, 34);

    // A roster remains on the same side even if the individual holding this role disconnects.
    public static bool? ResolveRosterSide(string roster, IEnumerable<(string Roster, bool CounterTerrorist)> observed,
        bool? formalTeamAIsCounterTerrorist, bool switchObservedSides = false)
    {
        if (roster is not ("A" or "B")) return null;
        var teamA = observed.Where(seat => seat.Roster is "A" or "B")
            .Select(seat => seat.Roster == "A" ? seat.CounterTerrorist : !seat.CounterTerrorist).Distinct().ToArray();
        if (teamA.Length > 1) return null; // Momentary side swaps can expose a mixed roster.
        // At round prestart, players still show the old side when the engine has queued a swap.
        // The formal fallback already describes the upcoming round once the swap is confirmed.
        var side = teamA.Length == 1 ? teamA[0] != switchObservedSides : formalTeamAIsCounterTerrorist;
        return roster == "A" ? side : !side;
    }
}

/// <summary>Gameplay sampling clock. Boundary ticks and pause intervals do not count toward the fifteen seconds.</summary>
public sealed class AbilityRewindClock
{
    private AbilityRewindRound? _round;
    private int _lastTick;
    private bool _wasPlaying;
    private double _elapsedMilliseconds;
    public int? InitialRoundSeconds { get; private set; }

    public (long Milliseconds, bool NewTimeline) Observe(AbilityRewindRound round, int tick,
        float secondsPerTick, bool playing, int nativeRoundSeconds = 0)
    {
        var reset = round != _round || tick < _lastTick;
        if (reset)
        {
            _elapsedMilliseconds = 0;
            InitialRoundSeconds = null;
        }
        else if (_wasPlaying && playing && float.IsFinite(secondsPerTick) && secondsPerTick > 0)
            _elapsedMilliseconds += (tick - _lastTick) * (double)secondsPerTick * 1000;
        // Setting round time remaining updates the engine's duration field. Freeze the cap before it can change.
        if (playing && nativeRoundSeconds > 0) InitialRoundSeconds ??= nativeRoundSeconds;
        _round = round;
        _lastTick = tick;
        _wasPlaying = playing;
        return ((long)_elapsedMilliseconds, reset);
    }

    public void Clear()
    {
        _round = null;
        _lastTick = 0;
        _wasPlaying = false;
        _elapsedMilliseconds = 0;
        InitialRoundSeconds = null;
    }
}

/// <summary>Records current-round state only; sampling uses monotonic gameplay time, not wall-clock time.</summary>
public sealed class AbilityRewindHistory
{
    private const long SampleMilliseconds = 250;
    private const long HistoryMilliseconds = 20_000;
    private const long RewindMilliseconds = 15_000;
    private readonly Queue<AbilityRewindFrame> _frames = new();
    private AbilityRewindRound? _round;
    private long? _lastSample;

    public bool Record(AbilityRewindFrame frame)
    {
        if (frame.GameplayMilliseconds < 0 || !double.IsFinite(frame.RoundSecondsLeft)) return false;
        if (_round != frame.Round)
        {
            Clear();
            _round = frame.Round;
        }
        if (_lastSample.HasValue && frame.GameplayMilliseconds - _lastSample.Value < SampleMilliseconds) return false;
        _lastSample = frame.GameplayMilliseconds;
        while (_frames.TryPeek(out var oldest) && frame.GameplayMilliseconds - oldest.GameplayMilliseconds > HistoryMilliseconds)
            _frames.Dequeue();
        _frames.Enqueue(CopyFrame(frame));
        return true;
    }

    public AbilityRewindFrame? Find(AbilityRewindRound round, long nowMilliseconds)
    {
        if (round != _round || nowMilliseconds < RewindMilliseconds || nowMilliseconds < _lastSample) return null;
        var target = nowMilliseconds - RewindMilliseconds;
        var frame = _frames.LastOrDefault(candidate => candidate.GameplayMilliseconds <= target
            && target - candidate.GameplayMilliseconds <= SampleMilliseconds * 2);
        return frame is null ? null : CopyFrame(frame);
    }

    public void Clear()
    {
        _frames.Clear();
        _round = null;
        _lastSample = null;
    }

    private static AbilityRewindFrame CopyFrame(AbilityRewindFrame frame) => frame with
    {
        Players = frame.Players.Select(player => player with { Role = CopyRole(player.Role) }).ToArray(),
        CarriedWeapons = frame.CarriedWeapons.Select(weapon => weapon with { Reserves = weapon.Reserves?.ToArray() }).ToArray(),
        LooseBomb = frame.LooseBomb is { } bomb ? bomb with { Reserves = bomb.Reserves?.ToArray() } : null,
        SettledLives = frame.SettledLives?.ToArray(),
        SnowKicks = frame.SnowKicks?.ToArray(),
    };

    private static AbilityRewindRole CopyRole(AbilityRewindRole state) => state with
    {
        CrossRound = new Dictionary<string, string>(state.CrossRound, StringComparer.Ordinal),
        Temporary = new Dictionary<string, string>(state.Temporary, StringComparer.Ordinal),
        RemainingEffects = new Dictionary<string, TimeSpan>(state.RemainingEffects, StringComparer.Ordinal),
    };
}

/// <summary>Preflights the entire restore before any engine operation. Inputs exclude planted C4 and non-inventory entities.</summary>
public static class AbilityRewindPlanner
{
    public static AbilityRewindPlan? Build(
        AbilityRewindRound round, AbilityRewindFrame frame, string casterSeatId,
        IReadOnlyList<AbilityRewindPlayer> currentPlayers, IReadOnlyList<AbilityRewindWeapon> currentWeapons,
        bool plantedC4, double initialRoundSeconds, int maximumMoney, DateTimeOffset? restoreAt = null)
    {
        var savedWeapons = frame.InventoryAndBomb().ToArray();
        if (frame.Round != round || !double.IsFinite(initialRoundSeconds) || initialRoundSeconds <= 0
            || !double.IsFinite(frame.RoundSecondsLeft) || maximumMoney < 0
            || !frame.Players.All(ValidSavedPlayer) || savedWeapons.Count(weapon => weapon.IsC4) > 1
            || frame.LooseBomb is { } bomb && (!bomb.IsC4 || bomb.OwnerSeatId is not null
                || bomb.LoosePosition is not { } position || !Finite(position)
                || (bomb.LooseAngles is { } angles && !Finite(angles))
                || (bomb.LooseVelocity is { } velocity && !Finite(velocity)))
            || !TryIndex(frame.Players, player => player.SeatId, out var oldSeats)
            || !TryIndex(currentPlayers, player => player.SeatId, out var liveSeats)
            || oldSeats.Count != liveSeats.Count
            || !liveSeats.TryGetValue(casterSeatId, out var caster) || caster.RoleId != "istaru" || !caster.Alive
            || !TryIndex(savedWeapons, weapon => weapon.EntityId, out _)
            || !TryIndex(currentWeapons, weapon => weapon.EntityId, out var liveWeapons)) return null;

        // Never recreate another unplanted bomb over one already present under a different identity.
        if (!plantedC4 && currentWeapons.Any(current => current.IsC4
            && !savedWeapons.Any(saved => saved.IsC4 && saved.EntityId == current.EntityId))) return null;

        var weapons = new List<AbilityRewindWeaponPlan>();
        var retained = new HashSet<uint>();
        foreach (var saved in savedWeapons)
        {
            if (plantedC4 && saved.IsC4) continue;
            if (saved.EntityId == 0 || (saved.OwnerSeatId is { } owner
                ? !oldSeats.TryGetValue(owner, out var seat) || !seat.Alive : saved != frame.LooseBomb))
                return null;
            var recreate = !liveWeapons.TryGetValue(saved.EntityId, out var live);
            if (!recreate && (live!.Item != saved.Item || live.IsC4 != saved.IsC4)) return null;
            retained.Add(saved.EntityId);
            weapons.Add(new(saved, recreate));
        }
        var remove = currentWeapons.Where(weapon => weapon.OwnerSeatId is { } seat && liveSeats.ContainsKey(seat)
                && !retained.Contains(weapon.EntityId) && !(plantedC4 && weapon.IsC4))
            .Select(weapon => weapon.EntityId).ToArray();
        var owners = weapons.ToDictionary(weapon => weapon.Desired.EntityId, weapon => weapon.Desired.OwnerSeatId);
        var players = new List<AbilityRewindPlayerPlan>();
        foreach (var saved in frame.Players)
        {
            if (!liveSeats.TryGetValue(saved.SeatId, out var current) || current.RoleId != saved.RoleId
                || current.ParticipantId != saved.ParticipantId) return null;
            var isCaster = saved.SeatId == casterSeatId;
            var money = (long)saved.Money;
            // The caster keeps their own charge, including a purchase made after the snapshot.
            if (isCaster && current.Role.Purchased && !saved.Role.Purchased)
                money -= AbilitySeatState.ChargePrice(Math.Max(0, current.Role.PurchaseCount - 1));
            var balance = (int)Math.Clamp(money, 0, maximumMoney);
            var role = AbilityRewindRoleClock.Rebase(saved.Role, frame.CapturedAt, restoreAt);
            if (isCaster)
                role = role with
                {
                    Charge = current.Role.Charge, Purchased = current.Role.Purchased,
                    PurchaseCount = current.Role.PurchaseCount, Used = current.Role.Used
                };
            // The persisted ledger is used when a seat reconnects. Do not restore the old,
            // pre-purchase balance from it after restoring a different balance in the engine.
            var crossRound = new Dictionary<string, string>(role.CrossRound, StringComparer.Ordinal)
            {
                [SeatEconomyLedger.BalanceStateKey] = balance.ToString(CultureInfo.InvariantCulture),
                [SeatEconomyLedger.MaximumStateKey] = maximumMoney.ToString(CultureInfo.InvariantCulture),
            };
            role = role with { CrossRound = crossRound };
            // A planted C4 is not in anyone's inventory. Keep the current weapon
            // when it still belongs to the restored seat rather than selecting the bomb.
            var active = OwnedBySavedSeat(saved.ActiveWeapon) ? saved.ActiveWeapon
                : OwnedBySavedSeat(current.ActiveWeapon) ? current.ActiveWeapon : null;
            players.Add(new(saved with { Money = balance, Role = role, ActiveWeapon = active },
                saved.Alive ? AbilityRewindRules.GracePeriod : TimeSpan.Zero));

            bool OwnedBySavedSeat(uint? handle) => handle is uint id
                && owners.TryGetValue(id, out var owner) && owner == saved.SeatId;
        }
        return new(round, frame.GameplayMilliseconds, Math.Clamp(frame.RoundSecondsLeft, 0, initialRoundSeconds), players, weapons, remove,
            frame.SettledLives?.ToArray() ?? [], frame.SnowKicks?.ToArray() ?? []);
    }

    private static bool ValidSavedPlayer(AbilityRewindPlayer player) =>
        !string.IsNullOrWhiteSpace(player.SeatId) && (!player.Alive || player.Health > 0)
        && Finite(player.Position) && Finite(player.Angles) && Finite(player.Velocity);

    private static bool Finite(Vector3 vector) =>
        float.IsFinite(vector.X) && float.IsFinite(vector.Y) && float.IsFinite(vector.Z);

    private static bool TryIndex<T, TKey>(IEnumerable<T> values, Func<T, TKey> key, out Dictionary<TKey, T> index) where TKey : notnull
    {
        index = new();
        foreach (var value in values)
        {
            if (!index.TryAdd(key(value), value)) return false;
        }
        return true;
    }
}

internal static class AbilityRewindRoleClock
{
    private static readonly string[] ScalarDeadlines =
        [MedicRoleHandler.RecentDamageStateKey, MedicRoleHandler.CooldownStateKey, BalanceRoleHandler.NextDecayStateKey];

    public static AbilityRewindRole Rebase(AbilityRewindRole role, DateTimeOffset? capturedAt, DateTimeOffset? restoreAt)
    {
        if (capturedAt is not { } captured || restoreAt is not { } restored || captured == restored
            || role.Temporary.Count == 0) return role;

        // RecoverableUntil is already stored as durations. The role handlers also encode
        // these separate deadlines in the persisted round state.
        var offset = restored - captured;
        var temporary = new Dictionary<string, string>(role.Temporary, StringComparer.Ordinal);
        foreach (var key in ScalarDeadlines)
        {
            if (temporary.TryGetValue(key, out var text)
                && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var expiry))
                temporary[key] = Shift(expiry, offset).ToString("O", CultureInfo.InvariantCulture);
        }
        WitchRoleHandler.RebasePoisonClock(temporary, offset);
        return role with { Temporary = temporary };
    }

    internal static DateTimeOffset Shift(DateTimeOffset deadline, TimeSpan offset) =>
        new(Math.Clamp(deadline.UtcTicks + offset.Ticks, DateTimeOffset.MinValue.UtcTicks, DateTimeOffset.MaxValue.UtcTicks),
            TimeSpan.Zero);
}
