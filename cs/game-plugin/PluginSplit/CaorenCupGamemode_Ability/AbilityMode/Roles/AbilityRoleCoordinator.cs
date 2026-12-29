namespace Caoren.AbilityMode;

public sealed class AbilityRoleCoordinator
{
    private readonly AbilityRoleRegistry _registry;
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<int> _maximumMoney;
    private readonly Func<AbilitySeatState, int, AbilityEffectResult>? _witchUltimate;
    private readonly Func<AbilitySeatState, int, AbilityEffectResult>? _istaruUltimate;
    private Dictionary<string, AbilityRolePlayer> _players = new(StringComparer.Ordinal);

    public AbilityRoleCoordinator(
        AbilityRoleRegistry registry,
        MovementModifierService movement,
        Func<DateTimeOffset>? now = null,
        Func<int>? maximumMoney = null,
        Func<AbilitySeatState, int, AbilityEffectResult>? witchUltimate = null,
        Func<AbilitySeatState, int, AbilityEffectResult>? istaruUltimate = null)
    {
        _registry = registry;
        Movement = movement;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _maximumMoney = maximumMoney ?? (() => 16_000);
        _witchUltimate = witchUltimate;
        _istaruUltimate = istaruUltimate;
        ActiveHandlers = BuildActiveHandlers();
    }

    public MovementModifierService Movement { get; }
    public MedicRoleHandler Medic { get; } = new();
    public BerserkerRoleHandler Berserker { get; } = new();
    public TankRoleHandler Tank { get; } = new();
    public CapitalistRoleHandler Capitalist { get; } = new();
    public BalanceRoleHandler Balance { get; } = new();
    public CommanderRoleHandler Commander { get; } = new();
    public AssassinRoleHandler Assassin { get; } = new();
    public GlassCannonRoleHandler GlassCannon { get; } = new();
    public UtilitySpecialistRoleHandler UtilitySpecialist { get; } = new();
    public SkyCourierRoleHandler SkyCourier { get; } = new();
    public SnowGolemRoleHandler SnowGolem { get; } = new();
    public WitchRoleHandler Witch { get; } = new();
    public IReadOnlyDictionary<string, IAbilityEffectHandler> ActiveHandlers { get; }
    public IReadOnlyCollection<AbilityRolePlayer> Players => _players.Values;

    public void BindSeats(IEnumerable<AbilitySeatState> seats)
    {
        var incoming = seats.ToDictionary(seat => seat.SeatId, StringComparer.Ordinal);
        foreach (var removed in _players.Keys.Except(incoming.Keys, StringComparer.Ordinal).ToArray())
            _players.Remove(removed);
        foreach (var seat in incoming.Values)
        {
            if (_players.TryGetValue(seat.SeatId, out var existing) && ReferenceEquals(existing.Seat, seat)) continue;
            var player = CreatePlayer(seat);
            _players[seat.SeatId] = player;
            if (player.IsAlive && seat.AbilityId == "tank"
                && !Tank.IsUltimateActive(seat, _now()))
                Tank.ApplyPassiveMovement(seat, Movement);
            Medic.RestoreSpeed(Movement, seat, _now());
        }
    }

    // New BP seats have no live effects. Build their bindings without disturbing
    // the current players or movement modifiers if publication later fails.
    internal Action PrepareFreshSeats(IEnumerable<AbilitySeatState> seats)
    {
        var players = seats.ToDictionary(seat => seat.SeatId, CreatePlayer, StringComparer.Ordinal);
        return () => _players = players;
    }

    private AbilityRolePlayer CreatePlayer(AbilitySeatState seat)
    {
        var player = new AbilityRolePlayer(seat)
        {
            IsAlive = seat.IsAlive,
            IsConnected = seat.IsConnected,
        };
        new SeatEconomyLedger().TryRestore(player);
        Balance.RestoreTemporaryHealth(player);
        Tank.RestoreManagedHealth(player);
        return player;
    }

    public AbilityRolePlayer? GetPlayer(string seatId) => _players.GetValueOrDefault(seatId);

    public void OnSpawn(AbilityRolePlayer player, int originalMaxHealth)
    {
        // Reconnects can spawn a new pawn without a death callback.
        if (player.BoundLifeKey != player.Seat.CurrentLifeKey)
        {
            ClearLifeEffects(player);
            player.BoundLifeKey = player.Seat.CurrentLifeKey;
        }
        player.IsAlive = true;
        if (player.Seat.AbilityId == "tank")
        {
            Tank.ApplySpawn(player, originalMaxHealth);
            if (!Tank.IsUltimateActive(player.Seat, _now()))
                Tank.ApplyPassiveMovement(player.Seat, Movement);
        }
        else if (player.Seat.AbilityId == "glass_cannon")
        {
            player.RoleMaxHealth = GlassCannon.GetRoleMaxHealth(player.Seat, originalMaxHealth);
            player.BaseHealth = Math.Min(player.BaseHealth <= 0 ? player.RoleMaxHealth : player.BaseHealth, player.RoleMaxHealth);
        }
        else
        {
            player.RoleMaxHealth = Math.Max(1, originalMaxHealth);
        }
    }

    public MedicShotResult ResolveMedicShot(
        AbilitySeatState attacker,
        AbilitySeatState target,
        bool isFirearm)
    {
        if (!_players.TryGetValue(target.SeatId, out var targetPlayer))
            return new(false, false, 0, 1, TimeSpan.Zero);
        var result = Medic.ResolveFriendlyShot(
            attacker,
            target,
            _now(),
            isFirearm,
            targetPlayer.BaseHealth,
            targetPlayer.RoleMaxHealth);
        if (result.Triggered)
        {
            targetPlayer.BaseHealth = Math.Min(targetPlayer.RoleMaxHealth, targetPlayer.BaseHealth + result.Healing);
            Medic.ApplySpeed(Movement, target, result, _now());
        }
        return result;
    }

    public void RecordActualHealthLoss(AbilitySeatState target, int actualHealthLoss)
    {
        if (actualHealthLoss <= 0) return;
        var now = _now();
        Medic.RecordActualHealthLoss(target, now, actualHealthLoss);
        Assassin.ObserveActualHealthDamage(target, actualHealthLoss, now);
    }

    internal int ApplyGlassCannonHit(GlassCannonRoleHandler.ExplosionHit hit, int currentHealth)
    {
        var damage = Balance.AbsorbDamage(hit.Target, hit.Damage, isTrueDamage: true);
        var remaining = Math.Max(1, currentHealth - damage.RemainingLifeDamage);
        hit.Target.BaseHealth = remaining;
        RecordActualHealthLoss(hit.Target.Seat, currentHealth - remaining);
        return remaining;
    }

    public bool OnConfirmedKill(AbilityRolePlayer killer, AbilityRolePlayer victim) =>
        Berserker.OnConfirmedEnemyKill(killer, victim, finalDeathConfirmed: true);

    public void OnDeath(AbilityRolePlayer player)
    {
        player.IsAlive = false;
        GlassCannon.Clear(player.Seat); // Armed charges survive ordinary round transitions.
        ClearLifeEffects(player);
    }

    private void ClearLifeEffects(AbilityRolePlayer player)
    {
        if (player.Seat.AbilityId == "tank") Tank.EndUltimate(player.Seat, Movement, restorePenalty: false);
        if (player.Seat.AbilityId == "commander") Commander.Clear(player.Seat);
        Assassin.Clear(player.Seat);
        UtilitySpecialist.Clear(player.Seat);
        SkyCourier.Clear(player.Seat);
        SnowGolem.Clear(player.Seat);
        Witch.Clear(player.Seat);
        Balance.ClearTemporaryHealth(player);
        Movement.Remove(player.Seat.SeatId, WitchRoleHandler.MovementSource);
        Movement.Remove(player.Seat.SeatId, MedicRoleHandler.MovementSource);
        player.Seat.RecoverableUntil.Remove(MedicRoleHandler.SpeedStateKey);
        player.Seat.RoundTemporaryState.Remove(MedicRoleHandler.SpeedMultiplierStateKey);
    }

    public double GetIncomingDamageMultiplier(
        AbilitySeatState victim,
        bool isTrueDamage,
        RoleDamageKind damageKind,
        double signedFrontAngleDegrees,
        bool airborne = false,
        bool fall = false)
    {
        return victim.AbilityId switch
        {
            "berserker" => Berserker.GetIncomingDamageMultiplier(victim, isTrueDamage),
            "tank" => Tank.GetIncomingDamageMultiplier(victim, isTrueDamage, damageKind, signedFrontAngleDegrees, _now()),
            "snow_golem" => 1,
            "sky_courier" => SkyCourier.IncomingMultiplier(victim, isTrueDamage, airborne, fall),
            _ => 1,
        };
    }

    public double GetOutgoingDamageMultiplier(AbilitySeatState attacker, RoleDamageKind damageKind,
        double signedFrontAngleDegrees = 0, string weapon = "") =>
        attacker.AbilityId switch
        {
            "tank" => Tank.GetOutgoingLifeDamageMultiplier(attacker, damageKind, _now()),
            "assassin" when damageKind == RoleDamageKind.Firearm => Assassin.GetDamageMultiplier(attacker, signedFrontAngleDegrees),
            "glass_cannon" when damageKind == RoleDamageKind.Firearm => GlassCannon.GetFirearmMultiplier(attacker),
            "snow_golem" => SnowGolem.LifeDamageMultiplier(attacker, damageKind, _now()),
            "utility_specialist" => UtilitySpecialist.GetDamageMultiplier(damageKind, weapon),
            _ => 1,
        };

    public void Tick()
    {
        var now = _now();
        foreach (var player in _players.Values)
        {
            if (player.TemporaryHealth > 0) Balance.TickDecay(player, now);
            if (player.Seat.RecoverableUntil.TryGetValue(MedicRoleHandler.SpeedStateKey, out var speedUntil)
                && speedUntil <= now)
            {
                player.Seat.RecoverableUntil.Remove(MedicRoleHandler.SpeedStateKey);
                player.Seat.RoundTemporaryState.Remove(MedicRoleHandler.SpeedMultiplierStateKey);
                Movement.Remove(player.Seat.SeatId, MedicRoleHandler.MovementSource);
            }
            if (player.Seat.AbilityId == "tank"
                && player.Seat.RecoverableUntil.TryGetValue(TankRoleHandler.UltimateStateKey, out var tankUntil)
                && tankUntil <= now)
                Tank.EndUltimate(player.Seat, Movement, restorePenalty: player.IsAlive);
            if (player.Seat.AbilityId == "snow_golem"
                && player.Seat.RecoverableUntil.TryGetValue(SnowGolemRoleHandler.UltimateStateKey, out var snowUntil)
                && snowUntil <= now)
                SnowGolem.Clear(player.Seat);
            if (player.Seat.AbilityId == "assassin"
                && player.Seat.RecoverableUntil.TryGetValue(AssassinRoleHandler.ActiveStateKey, out var assassinUntil)
                && assassinUntil <= now)
                Assassin.EndUltimate(player.Seat);
        }
    }

    public void OnRoundEnded()
    {
        SnowGolem.ClearRound();
        foreach (var player in _players.Values)
        {
            player.Seat.RecoverableUntil.Remove(AbilityRewindRules.ProtectionKey);
            Berserker.OnRoundEnded(player.Seat);
            Tank.EndUltimate(player.Seat, Movement, restorePenalty: false);
            Balance.ClearTemporaryHealth(player);
            Commander.Clear(player.Seat);
            Assassin.Clear(player.Seat); UtilitySpecialist.Clear(player.Seat); SkyCourier.Clear(player.Seat); SnowGolem.Clear(player.Seat); Witch.Clear(player.Seat);
            Movement.Remove(player.Seat.SeatId, MedicRoleHandler.MovementSource);
            Movement.Remove(player.Seat.SeatId, WitchRoleHandler.MovementSource);
            player.Seat.RecoverableUntil.Remove(MedicRoleHandler.SpeedStateKey);
            player.Seat.RoundTemporaryState.Remove(MedicRoleHandler.SpeedMultiplierStateKey);
            player.Seat.RoundTemporaryState.Remove(MedicRoleHandler.CooldownStateKey);
            player.Seat.RoundTemporaryState.Remove(MedicRoleHandler.RecentDamageStateKey);
        }
    }

    public void ClearAll()
    {
        SnowGolem.ClearRound();
        foreach (var player in _players.Values)
        {
            Berserker.OnRoundEnded(player.Seat);
            Tank.OnCleanup(player.Seat, Movement);
            Balance.ClearTemporaryHealth(player);
            Commander.Clear(player.Seat);
            Assassin.Clear(player.Seat); GlassCannon.Clear(player.Seat); UtilitySpecialist.Clear(player.Seat); SkyCourier.Clear(player.Seat); SnowGolem.Clear(player.Seat); Witch.Clear(player.Seat);
            player.Seat.RecoverableUntil.Remove(MedicRoleHandler.SpeedStateKey);
            player.Seat.RoundTemporaryState.Remove(MedicRoleHandler.SpeedMultiplierStateKey);
            player.Seat.RoundTemporaryState.Remove(MedicRoleHandler.CooldownStateKey);
            player.Seat.RoundTemporaryState.Remove(MedicRoleHandler.RecentDamageStateKey);
        }
        Movement.ClearAll();
    }

    private IReadOnlyDictionary<string, IAbilityEffectHandler> BuildActiveHandlers()
    {
        var handlers = new Dictionary<string, IAbilityEffectHandler>(StringComparer.Ordinal);
        Add("medic", (seat, _) => Medic.ApplyUltimate(seat, _players.Values));
        Add("berserker", (seat, charge) => Berserker.ActivateUltimate(seat, charge));
        Add("tank", (seat, _) => Tank.ActivateUltimate(seat, Movement, _now()));
        Add("capitalist", (seat, charge) =>
        {
            var maximumMoney = Math.Max(0, _maximumMoney());
            var plan = Capitalist.BuildPlunderPlan(seat, _players.Values, charge, maximumMoney);
            if (!plan.Ok) return AbilityEffectResult.Failed(plan.Code, "当前没有可掠夺的敌方金钱。");
            var operationId = $"ult:{seat.CurrentLifeKey ?? seat.SeatId}";
            return Capitalist.TryApplyPlan(plan, _players.Values, operationId, maximumMoney)
                ? AbilityEffectResult.Succeeded()
                : AbilityEffectResult.Failed("ECONOMY_PLAN_STALE", "经济状态已变化，请重试。");
        });
        Add("balance", (seat, _) =>
        {
            if (!_players.TryGetValue(seat.SeatId, out var caster))
                return AbilityEffectResult.Failed("CASTER_NOT_BOUND", "施法者席位状态不存在。");
            var result = Balance.ApplyUltimate(caster, _players.Values, _now());
            return AbilityEffectResult.Succeeded(result.EmptyCast);
        });
        Add("commander", (seat, _) =>
        {
            var hasEnemies = _players.Values.Any(player => player.IsAlive && player.Seat.RosterTeam != seat.RosterTeam);
            return Commander.ActivateUltimate(seat, _now(), hasEnemies);
        });
        Add("assassin", (seat, charge) => Assassin.ActivateUltimate(seat, charge, _now()));
        Add("glass_cannon", (seat, _) => GlassCannon.ActivateUltimate(seat, _));
        Add("utility_specialist", (seat, charge) => UtilitySpecialist.ActivateUltimate(seat, charge, _now()));
        Add("sky_courier", (seat, _) => SkyCourier.ActivateUltimate(seat, _));
        Add("snow_golem", (seat, charge) => SnowGolem.ActivateUltimate(seat, charge, _now()));
        Add("witch", (seat, charge) => _witchUltimate?.Invoke(seat, charge)
            ?? AbilityEffectResult.Failed("PROTOTYPE_UNAVAILABLE", "女巫伤害适配尚未就绪。"));
        Add("istaru", (seat, charge) => _istaruUltimate?.Invoke(seat, charge)
            ?? AbilityEffectResult.Failed("PROTOTYPE_UNAVAILABLE", "伊斯塔露回溯适配尚未就绪。"));
        return handlers;

        void Add(string roleId, Func<AbilitySeatState, int, AbilityEffectResult> apply)
        {
            if (_registry.IsEnabled(roleId)) handlers[roleId] = new DelegatingEffectHandler(apply);
        }
    }

    private sealed class DelegatingEffectHandler(Func<AbilitySeatState, int, AbilityEffectResult> apply)
        : IAbilityEffectHandler
    {
        public AbilityEffectResult TryCreateEffect(AbilitySeatState seat, int currentCharge) => apply(seat, currentCharge);
    }
}
