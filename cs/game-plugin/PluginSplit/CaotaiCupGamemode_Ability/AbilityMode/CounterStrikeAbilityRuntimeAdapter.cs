using Caoren;
using CaotaiCup.Contracts;
using CaotaiCup.Contracts.MatchRuntime;
using CaotaiCup.Features;
using CaotaiCup.Gamemodes.Ability;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Events;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;
using System.Numerics;
using Timer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace Caoren.AbilityMode;

public sealed partial class CounterStrikeAbilityRuntimeAdapter
{
    private readonly BasePlugin _plugin;
    private readonly RuntimePersistence _persistence;
    private readonly AbilityCommandService _commands;
    private readonly DamagePipeline _damagePipeline = new(new NoopDamageEngine());
    private readonly AbilityRoleRegistry _roleRegistry;
    private readonly AbilityRoleCoordinator _roles;
    private readonly Dictionary<string, Queue<DamagePreparation>> _pendingDamage = new(StringComparer.Ordinal);
    private readonly Dictionary<(AbilitySeatState Seat, int Generation), CapitalistKillRewardObservation> _pendingCapitalistAwards = new();
    private readonly Dictionary<string, DamagePreparation> _lastDamageByVictim = new(StringComparer.Ordinal);
    private readonly Dictionary<string, float> _baselineVelocityBySteamId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _baselineMaxHealthBySteamId = new(StringComparer.Ordinal);
    private readonly AbilityHudSurface _standaloneHud = new();
    private CounterStrikeUtilityShotSpread? _utilityShotSpread;
    private Timer? _hudTimer;
    private float? _freezeEndedAt;
    private int _roundSequence;
    private int _callbackGeneration;
    private bool _registered;
    private bool _seatsDirty;

    /// <summary>供插件提供最新席位来源（由分配表构建）；中途分配后置脏，回合开始时统一应用。</summary>
    public Func<AbilitySyncConfig?>? SeatConfigProvider { get; set; }

    /// <summary>标记席位需要重新对齐；真正生效发生在下一个回合开始。</summary>
    public void MarkSeatsDirty() => _seatsDirty = true;

    /// <summary>异能运行时是否处于进行中（用于提示“下回合生效”）。</summary>
    public bool IsRuntimeRunning => IsRunning();

    public CounterStrikeAbilityRuntimeAdapter(BasePlugin plugin, AbilityRoleSettings roleSettings, string statePath)
    {
        _plugin = plugin;
        var catalog = AbilityDefinitionCatalog.CreateProduction();
        _roleRegistry = AbilityRoleRegistry.Create(roleSettings);
        _persistence = new RuntimePersistence(statePath, catalog);
        Controller = new AbilityRuntimeController(catalog, _persistence, _roleRegistry);
        _roles = new AbilityRoleCoordinator(_roleRegistry, Controller.Movement, maximumMoney: GetMaximumMoney,
            witchUltimate: ApplyWitchUltimate, istaruUltimate: PrepareIstaruRewind);
        Controller.Runtime.BeforeRoundChange += _roles.OnRoundEnded;
        _commands = new AbilityCommandService(Controller.Runtime.Charges, _roles.ActiveHandlers);
        _damagePipeline.Replacements.Add(new RoleMedicDamageReplacement(this));
        _damagePipeline.AttackerModifiers.Add(new RoleAttackerDamageModifier(this));
        _damagePipeline.VictimMitigations.Add(new RoleVictimDamageModifier(this));
    }

    public AbilityRuntimeController Controller { get; }

    // These listeners receive combat events even when another mode is active.
    // Compile only their entry points, without accessing an event or starting a role.
    private static void PrepareCombatCallbacks() =>
        new WarmupPlan([], typeof(CounterStrikeAbilityRuntimeAdapter))
            .LimitTo(typeof(CounterStrikeAbilityRuntimeAdapter), nameof(OnWeaponFire),
                nameof(OnPlayerTakeDamagePre), nameof(OnPlayerHurt), nameof(OnPlayerDeath))
            .PrepareImmediately();

    public void Register()
    {
        if (_registered) return;
        PrepareCombatCallbacks();
        _plugin.AddCommand("css_ability_runtime_start", "内部异能运行时开始", OnRuntimeStartCommand);
        _plugin.AddCommand("css_ability_runtime_round_start", "内部异能运行时权威回合开始", OnRuntimeRoundStartCommand);
        _plugin.AddCommand("css_ability_runtime_stop", "内部异能运行时停止", OnRuntimeStopCommand);
        _plugin.AddCommand("css_ability_runtime_substitute", "内部异能运行时正式替补", OnRuntimeSubstituteCommand);
        _plugin.AddCommand("css_ability_runtime_round_control", "内部异能运行时回合控制", OnRuntimeRoundControlCommand);
        _plugin.AddCommand("css_ability_runtime_restore", "内部异能运行时恢复检查点", OnRuntimeRestoreCommand);
        _plugin.AddCommand("css_charge", "购买异能充能：/charge buy", OnChargeCommand);
        _plugin.AddCommand("charge", "购买异能充能：/charge buy", OnChargeCommand);
        _plugin.AddCommand("css_ult", "使用职业主动技能：/ult", OnUltCommand);
        _plugin.AddCommand("ult", "使用职业主动技能：/ult", OnUltCommand);
        _plugin.AddCommand("css_ability_hud_toggle", "切换异能屏幕 HUD", OnAbilityHudToggleCommand);
        _plugin.AddCommand("ability_hud_toggle", "切换异能屏幕 HUD", OnAbilityHudToggleCommand);
        _plugin.RegisterEventHandler<EventRoundStart>(OnRoundStart, HookMode.Post);
        _plugin.RegisterEventHandler<EventRoundFreezeEnd>(OnFreezeEnd, HookMode.Post);
        _plugin.RegisterEventHandler<EventRoundPrestart>(OnRoundPrestart, HookMode.Post);
        _plugin.RegisterEventHandler<EventRoundEnd>(OnRoundEnd, HookMode.Post);
        _plugin.RegisterEventHandler<EventPlayerSpawn>(OnPlayerSpawn, HookMode.Post);
        _plugin.RegisterEventHandler<EventPlayerJump>(OnTankJump, HookMode.Post);
        _plugin.RegisterEventHandler<EventPlayerDeath>(OnPlayerDeath, HookMode.Post);
        _plugin.RegisterEventHandler<EventPlayerDeath>(OnAbilityCandidateDeath, HookMode.Pre);
        _plugin.RegisterEventHandler<EventPlayerHurt>(OnPlayerHurt, HookMode.Post);
        _plugin.RegisterEventHandler<EventPlayerDisconnect>(OnPlayerDisconnect, HookMode.Post);
        _plugin.RegisterEventHandler<EventWeaponFire>(OnWeaponFire, HookMode.Post);
        _plugin.RegisterEventHandler<EventBombPlanted>(OnBombPlanted, HookMode.Post);
        _plugin.RegisterEventHandler<EventBombDefused>(OnBombDefused, HookMode.Post);
        _plugin.RegisterEventHandler<EventDecoyStarted>(OnDecoyStarted, HookMode.Post);
        _plugin.RegisterEventHandler<EventGrenadeThrown>(OnUtilityGrenadeThrown, HookMode.Post);
        _plugin.RegisterEventHandler<EventPlayerBlind>(OnUtilityPlayerBlind, HookMode.Post);
        _plugin.RegisterEventHandler<EventPlayerChat>(OnPlayerChat, HookMode.Pre);
        _plugin.RegisterListener<Listeners.OnPlayerTakeDamagePre>(OnPlayerTakeDamagePre);
        _plugin.RegisterListener<Listeners.OnPlayerButtonsChanged>(OnAbilityButtonsChanged);
        _plugin.RegisterListener<Listeners.CheckTransmit>(OnAbilityCheckTransmit);
        _plugin.RegisterListener<Listeners.OnTick>(OnTick);
        RegisterUtilityAcquireHook();
        RegisterUtilityShotSpread();
        RegisterIstaruNative();
        _registered = true;
        if (Controller.Hud.IsRunning) StartHudTimer();
    }

    public AbilitySyncConfig? LoadConfirmedConfig() =>
        _persistence.LoadConfirmedConfigAsync().GetAwaiter().GetResult();

    public AbilityRoleValidationResult ValidateRoleConfig(AbilitySyncConfig config)
    {
        var roles = _roleRegistry.ValidateSelectedRoles(config);
        if (roles.Ok && config.AbilityModeEnabled && _utilityShotSpread is null
            && config.Seats.Any(seat => seat.AbilityId == "utility_specialist"))
            return new(false, "PROTOTYPE_UNAVAILABLE", "当前服务端尚未通过道具手强闪散布验收。");
        if (roles.Ok && config.AbilityModeEnabled && _istaruNative is null
            && config.Seats.Any(seat => seat.AbilityId == "istaru"))
            return new(false, "PROTOTYPE_UNAVAILABLE", "当前服务端版本未验证伊斯塔露完整回溯。");
        return roles;
    }

    public void SaveConfirmedConfig(AbilitySyncConfig config) =>
        _persistence.SaveConfirmedConfigAsync(config).GetAwaiter().GetResult();

    internal RuntimeInitializationResult CommitConfirmedConfig(AbilitySyncConfig config) =>
        Controller.CommitConfirmedConfigAsync(config, _roles).GetAwaiter().GetResult();

    public RuntimeInitializationResult ApplyConfirmedConfig(AbilitySyncConfig config)
    {
        if (config.AbilityModeEnabled && ValidateRoleConfig(config) is { Ok: false } validation)
            return new(false, Code: validation.Code);
        var result = Controller.InitializeFromConfirmedAsync(config).GetAwaiter().GetResult();
        if (result.Ok && Controller.Runtime.State is { } state)
            _roles.BindSeats(state.Seats.Values);
        return result;
    }

    public void ClearRuntime()
    {
        LocalRoundAuthority = false;
        ClearIstaruHistory();
        ReleaseIstaruRoundClock();
        _callbackGeneration++;
        _berserkerRecoil.Clear();
        _pendingDamage.Clear();
        ClearCandidateRoundState();
        _lastDamageByVictim.Clear();
        RestoreManagedMovement();
        RestoreManagedHealth();
        _roles.ClearAll();
        StopHudTimer();
        _pendingDamage.Clear();
        _lastDamageByVictim.Clear();
        Controller.ClearAsync().GetAwaiter().GetResult();
    }

    public void Unload(bool hotReload)
    {
        _istaruPreparation = null;
        _rewindWarmup.Cancel();
        _rewindWarmup.Dispose();
        ClearIstaruHistory();
        ReleaseIstaruRoundClock();
        _callbackGeneration++;
        _berserkerRecoil.Clear();
        if (Controller.Runtime.State is not null)
        {
            SynchronizeAllOnlineRolePlayers();
            Controller.FlushNowAsync().GetAwaiter().GetResult();
        }
        RestoreManagedMovement();
        RestoreManagedHealth();
        StopHudTimer();
        Controller.Hud.Stop();
        Controller.Movement.ClearAll();
        if (!hotReload)
        {
            _roles.ClearAll();
            Controller.ClearAsync().GetAwaiter().GetResult();
        }
        if (_registered)
        {
            UnregisterUtilityAcquireHook();
            UnregisterUtilityShotSpread();
            try { _plugin.DeregisterEventHandler<EventRoundStart>(OnRoundStart, HookMode.Post); } catch { }
            try { _plugin.DeregisterEventHandler<EventRoundFreezeEnd>(OnFreezeEnd, HookMode.Post); } catch { }
            try { _plugin.DeregisterEventHandler<EventRoundPrestart>(OnRoundPrestart, HookMode.Post); } catch { }
            try { _plugin.DeregisterEventHandler<EventRoundEnd>(OnRoundEnd, HookMode.Post); } catch { }
            try { _plugin.DeregisterEventHandler<EventPlayerSpawn>(OnPlayerSpawn, HookMode.Post); } catch { }
            try { _plugin.DeregisterEventHandler<EventPlayerJump>(OnTankJump, HookMode.Post); } catch { }
            try { _plugin.DeregisterEventHandler<EventPlayerDeath>(OnPlayerDeath, HookMode.Post); } catch { }
            try { _plugin.DeregisterEventHandler<EventPlayerDeath>(OnAbilityCandidateDeath, HookMode.Pre); } catch { }
            try { _plugin.DeregisterEventHandler<EventPlayerHurt>(OnPlayerHurt, HookMode.Post); } catch { }
            try { _plugin.DeregisterEventHandler<EventPlayerDisconnect>(OnPlayerDisconnect, HookMode.Post); } catch { }
            try { _plugin.DeregisterEventHandler<EventWeaponFire>(OnWeaponFire, HookMode.Post); } catch { }
            try { _plugin.DeregisterEventHandler<EventBombPlanted>(OnBombPlanted, HookMode.Post); } catch { }
            try { _plugin.DeregisterEventHandler<EventDecoyStarted>(OnDecoyStarted, HookMode.Post); } catch { }
            try { _plugin.DeregisterEventHandler<EventGrenadeThrown>(OnUtilityGrenadeThrown, HookMode.Post); } catch { }
            try { _plugin.DeregisterEventHandler<EventPlayerBlind>(OnUtilityPlayerBlind, HookMode.Post); } catch { }
            try { _plugin.DeregisterEventHandler<EventBombDefused>(OnBombDefused, HookMode.Post); } catch { }
            try { _plugin.DeregisterEventHandler<EventPlayerChat>(OnPlayerChat, HookMode.Pre); } catch { }
            try { _plugin.RemoveListener<Listeners.OnPlayerTakeDamagePre>(OnPlayerTakeDamagePre); } catch { }
            try { _plugin.RemoveListener<Listeners.OnPlayerButtonsChanged>(OnAbilityButtonsChanged); } catch { }
            try { _plugin.RemoveListener<Listeners.CheckTransmit>(OnAbilityCheckTransmit); } catch { }
            try { _plugin.RemoveListener<Listeners.OnTick>(OnTick); } catch { }
            _registered = false;
        }
        _persistence.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    private void OnRuntimeStartCommand(CCSPlayerController? player, CommandInfo info) => HandleRuntimeCommand(player, info, "start");
    private void OnRuntimeRoundStartCommand(CCSPlayerController? player, CommandInfo info) => HandleRuntimeCommand(player, info, "round_start");
    private void OnRuntimeStopCommand(CCSPlayerController? player, CommandInfo info) => HandleRuntimeCommand(player, info, "stop");
    private void OnRuntimeSubstituteCommand(CCSPlayerController? player, CommandInfo info) => HandleRuntimeCommand(player, info, "substitute");
    private void OnRuntimeRoundControlCommand(CCSPlayerController? player, CommandInfo info) => HandleRuntimeCommand(player, info, "round_control");
    private void OnRuntimeRestoreCommand(CCSPlayerController? player, CommandInfo info) => HandleRuntimeCommand(player, info, "restore");

    private void HandleRuntimeCommand(CCSPlayerController? player, CommandInfo info, string expectedAction)
    {
        if (player is not null || info.ArgCount < 2) return;
        try
        {
            var envelope = AbilitySyncInternalProtocol.Decode<AbilityRuntimeEnvelope>(info.GetArg(1));
            if (envelope.Action != expectedAction) return;
            DispatchEnvelope(envelope, expectedAction);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[草台杯] Invalid ability runtime command: {ex.Message}");
        }
    }

    /// <summary>本地权威入口：不经过网页桥接也能启动运行时（首批不使用 BP 同步）。</summary>
    public RuntimeOperationResult StartLocally(AbilitySyncConfig config, int roundSequence)
    {
        var applied = ApplyConfirmedConfig(config);
        if (!applied.Ok) return new RuntimeOperationResult(false, applied.Code);

        LocalRoundAuthority = true;
        var envelope = new AbilityRuntimeEnvelope(
            "start",
            config.MatchId,
            config.Revision,
            config.ContentDigest,
            1,
            BuildRoundKey(config.MatchId, roundSequence));
        DispatchEnvelope(envelope, "start");
        return Controller.Runtime.State is null
            ? new RuntimeOperationResult(false, "RUNTIME_NOT_STARTED")
            : new RuntimeOperationResult(true);
    }

    /// <summary>本地回合权威：为 true 时由 EventRoundStart 自行推进回合，不再等待网页下发 round_start。</summary>
    public bool LocalRoundAuthority { get; private set; }

    public static string BuildRoundKey(string matchId, int roundSequence) =>
        $"{matchId}:{Math.Max(1, roundSequence)}";

    private void AdvanceLocalRound()
    {
        var state = Controller.Runtime.State;
        if (!LocalRoundAuthority || state is null) return;
        var next = Math.Max(1, ResolveEngineRoundSequence() ?? (_roundSequence + 1));
        var roundKey = BuildRoundKey(state.MatchId, next);
        if (state.CurrentRoundKey == roundKey) return;
        var result = Controller.OnRoundStartAsync(roundKey).GetAwaiter().GetResult();
        if (result.Ok && Controller.Runtime.State is { } refreshed)
        {
            _roles.BindSeats(refreshed.Seats.Values);
            _roundSequence = next;
        }
    }

    private void DispatchEnvelope(AbilityRuntimeEnvelope envelope, string expectedAction)
    {
        var result = Controller.HandleAsync(envelope).GetAwaiter().GetResult();
        if (result.Code == "DUPLICATE_ROUND") return;
            if (!result.Ok)
            {
                Console.WriteLine($"[草台杯] Ability runtime command rejected: {result.Code} {result.Message}");
                return;
            }
            if (expectedAction is "start" or "round_start" or "restore")
            {
                _callbackGeneration++;
                ClearIstaruHistory();
                if (expectedAction == "restore")
                {
                    _pendingDamage.Clear();
                    _lastDamageByVictim.Clear();
                    RestoreManagedMovement();
                    RestoreManagedHealth();
                    _roles.ClearAll();
                }
                if (Controller.Runtime.State is { } state) _roles.BindSeats(state.Seats.Values);
                foreach (var tank in _roles.Players.Where(rolePlayer =>
                    rolePlayer.Seat.AbilityId == "tank" && rolePlayer.HasManagedHealthSnapshot))
                    ApplyRolePlayer(tank);
                _roundSequence = ParseRoundSequence(envelope.RoundKey);
                _freezeEndedAt = null;
                BindCurrentPlayers(false);
                StartHudTimer();
            }
            else if (expectedAction == "stop")
            {
                ClearIstaruHistory();
                ReleaseIstaruRoundClock();
                _callbackGeneration++;
                _pendingDamage.Clear();
                _lastDamageByVictim.Clear();
                RestoreManagedMovement();
                RestoreManagedHealth();
                _roles.ClearAll();
                StopHudTimer();
            }
            else if (expectedAction == "round_control")
            {
                FinishRoleRound();
            }
    }

    private HookResult OnRoundStart(EventRoundStart @event, GameEventInfo info)
    {
        if (!IsRunning()) return HookResult.Continue;
        ClearIstaruHistory();
        ClearCandidateRoundState();
        if (LocalRoundAuthority) AdvanceLocalRound();
        // 中途分配的职业在回合开始时统一生效，避免交火中途属性突变。
        ApplyPendingSeatChanges();
        _freezeEndedAt = null;
        var authoritativeRoundKey = Controller.Runtime.State?.CurrentRoundKey;
        if (string.IsNullOrWhiteSpace(authoritativeRoundKey)) return HookResult.Continue;
        _roundSequence = ParseRoundSequence(authoritativeRoundKey);
        _berserkerRecoil.Clear();
        if (Controller.Runtime.State is { } currentState) _roles.BindSeats(currentState.Seats.Values);
        _pendingDamage.Clear();
        _lastDamageByVictim.Clear();
        BindCurrentPlayers(false);
        return HookResult.Continue;
    }

    private HookResult OnFreezeEnd(EventRoundFreezeEnd @event, GameEventInfo info)
    {
        // The first-round guide can extend or shorten the freeze. A later rewind
        // can move RoundStartTime but must not restart the shopping clock.
        if (IsRunning()) _freezeEndedAt ??= Server.CurrentTime;
        return HookResult.Continue;
    }

    private HookResult OnRoundPrestart(EventRoundPrestart @event, GameEventInfo info)
    {
        ApplyIstaruRoundClock();
        if (Controller.Runtime.State is not { Lifecycle: AbilityRuntimeLifecycle.Running } state) return HookResult.Continue;
        var context = ReadFormalAbilitySnapshot(state) is { } formal
            ? BalanceRoundContext.FromFormalMatch(formal) : StandaloneBalanceRound();
        if (context is null) return HookResult.Continue;
        SynchronizeAllOnlineRolePlayers();
        foreach (var rolePlayer in _roles.Players)
        {
            if (rolePlayer.Seat.AbilityId != "balance") continue;
            _roles.Balance.TryApplyBuyPhase(rolePlayer, context, GetMaximumMoney());
        }
        ApplyAllRolePlayers();
        Controller.ScheduleCurrent();
        return HookResult.Continue;
    }

    private BalanceRoundContext StandaloneBalanceRound()
    {
        var round = ResolveEngineRoundSequence() ?? Math.Max(1, _roundSequence);
        var maxRounds = Math.Max(2, ConVar<int>.Find("mp_maxrounds")?.Value ?? 24);
        return new(round, Math.Max(1, maxRounds / 2), round > maxRounds);
    }

    private bool IsScoringEvent(int? reason = null)
    {
        // 本地模式热身时就绑定职业。只有正式对局能计分，换场信号不能结算第一回合。
        var localStage = LocalRoundAuthority ? CaotaiCupCoreAccess.TryGet()?.GameModes.State.Lifecycle : null;
        return CounterStrikeRoleAdapterRules.CanScore(ReadGameRules()?.WarmupPeriod == true, localStage, reason);
    }

    private HookResult OnRoundEnd(EventRoundEnd @event, GameEventInfo info)
    {
        var state = Controller.Runtime.State;
        if (state?.Lifecycle != AbilityRuntimeLifecycle.Running || state.CurrentRoundKey is null
            || !IsScoringEvent(@event.Reason)) return HookResult.Continue;
        foreach (var player in Utilities.GetPlayers())
            if (TryRealPlayer(player, out var realPlayer)) ObserveCapitalistReward(realPlayer!, EconomySource.RoundReward);
        var winner = ResolveRosterWinner(@event.Winner);
        var outcome = winner switch
        {
            "A" => RoundOutcome.TeamAWin,
            "B" => RoundOutcome.TeamBWin,
            _ => RoundOutcome.Draw,
        };
        var settled = Controller.OnRoundCompletedAsync(state.CurrentRoundKey, outcome).GetAwaiter().GetResult();
        if (!settled.Counted) return HookResult.Continue;
        ClearIstaruHistory();
        foreach (var rolePlayer in _roles.Players)
            _roles.GlassCannon.OnRoundEnded(rolePlayer.Seat);
        FinishRoleRound();
        return HookResult.Continue;
    }

    private void FinishRoleRound()
    {
        _roles.OnRoundEnded();
        // 最后一击和奖励可能晚于上次 HUD 采样。回合收尾只同步现场，不把旧血量、金钱写回玩家。
        SynchronizeAllOnlineRolePlayers();
        Controller.FlushNowAsync().GetAwaiter().GetResult();
    }

    private HookResult OnPlayerSpawn(EventPlayerSpawn @event, GameEventInfo info)
    {
        if (!IsRunning() || !TryParticipant(@event.Userid, out var player)) return HookResult.Continue;
        var seat = FindSeat(player!);
        var roundKey = Controller.Runtime.State?.CurrentRoundKey;
        if (seat is null || roundKey is null) return HookResult.Continue;
        var wasConnected = seat.IsConnected;
        Controller.Runtime.Reconnect(seat.CurrentSteamId);
        seat.BeginLife(roundKey);
        _candidatePoisonMovement.Remove(seat.SeatId);
        SynchronizeRolePlayer(player!, seat, restoreLedgerOnReconnect: !wasConnected);
        if (_roles.GetPlayer(seat.SeatId) is { } rolePlayer)
        {
            var pawn = player!.PlayerPawn?.Value;
            var originalMax = pawn is { IsValid: true }
                ? GetOrCaptureBaselineMaxHealth(player, pawn)
                : 100;
            _roles.OnSpawn(rolePlayer, originalMax);
            ApplyRolePlayer(rolePlayer);
            if (seat.AbilityId is "glass_cannon" or "tank" && pawn is { IsValid: true })
                ConfirmSpawnHealth(player!, seat, pawn.EntityHandle.Raw, originalMax);
        }
        Controller.ScheduleCurrent();
        ApplyMovement(player!, seat);
        return HookResult.Continue;
    }

    private HookResult OnPlayerDeath(EventPlayerDeath @event, GameEventInfo info)
    {
        if (!IsRunning() || !TryParticipant(@event.Userid, out var victim)) return HookResult.Continue;
        var victimSeat = FindSeat(victim!);
        var state = Controller.Runtime.State;
        if (victimSeat is null || state?.CurrentRoundKey is null || !IsScoringEvent()) return HookResult.Continue;
        var lifeKey = victimSeat.CurrentLifeKey ?? victimSeat.BeginLife(state.CurrentRoundKey);
        AbilitySeatState? attackerSeat = null;
        if (TryParticipant(@event.Attacker, out var attacker))
        {
            attackerSeat = FindSeat(attacker!);
            if (attackerSeat is not null)
                SynchronizeRolePlayer(attacker!, attackerSeat, restoreLedgerOnReconnect: false);
        }
        if (attackerSeat is null || attackerSeat == victimSeat)
            attackerSeat = GetCandidateDeathSeat(victim!, victimSeat) ?? attackerSeat;
        var result = Controller.OnDeathAsync(lifeKey, victimSeat.SeatId, attackerSeat?.SeatId).GetAwaiter().GetResult();
        SettleCandidateSnowScore(victimSeat, lifeKey, attackerSeat, attacker, result.Counted);
        if (result.Counted)
        {
            if (victimSeat.AbilityId == "glass_cannon" && IsCurrentRoundOngoing(state))
                ApplyGlassCannonExplosion(victim!, victimSeat);
            if (_roles.GetPlayer(victimSeat.SeatId) is { } victimRole) _roles.OnDeath(victimRole);
            if (attackerSeat is not null && _roles.GetPlayer(attackerSeat.SeatId) is { } attackerRole
                && attackerRole.IsAlive && attackerSeat.RosterTeam != victimSeat.RosterTeam
                && _roles.GetPlayer(victimSeat.SeatId) is { } defeatedRole)
            {
                _roles.OnConfirmedKill(attackerRole, defeatedRole);
                ApplyRolePlayer(attackerRole);
            }
            if (attacker is not null && attackerSeat is { AbilityId: "capitalist", IsConnected: true }
                && attackerSeat.RosterTeam != victimSeat.RosterTeam && IsCurrentRoundOngoing(state))
                QueueCapitalistKillReward(attacker, attackerSeat, state);
            Controller.ScheduleCurrent();
        }
        if (_lastDamageByVictim.Remove(victimSeat.SeatId, out var lastDamage))
            _damagePipeline.ConfirmDeath(lastDamage, attackerSeat?.SeatId);
        return HookResult.Continue;
    }

    private HookResult OnDecoyStarted(EventDecoyStarted @event, GameEventInfo info)
    {
        if (!IsCurrentRoundOngoing(Controller.Runtime.State) || !TryParticipant(@event.Userid, out var player)
            || !player!.PawnIsAlive || FindSeat(player) is not { AbilityId: "sky_courier" } seat
            || !_roles.SkyCourier.IsPrepared(seat) || player.PlayerPawn.Value is not { IsValid: true } pawn)
            return HookResult.Continue;
        var origin = new Vector3(@event.X, @event.Y, @event.Z);
        var used = _roles.SkyCourier.TryTeleport(seat, origin,
            candidate => VerifyAbilityLanding(pawn, origin, candidate),
            point =>
            {
                if (!pawn.IsValid || !player.PawnIsAlive || player.PlayerPawn.Value?.EntityHandle.Raw != pawn.EntityHandle.Raw)
                    return false;
                pawn.Teleport(ToEngineVector(point), null, ToEngineVector(Vector3.Zero));
                return true;
            });
        if (used.Ok) Controller.ScheduleCurrent();
        Controller.Hud.SetPrompt(seat.SeatId, used.Ok ? "诱饵传送成功。" : used.Message, DateTimeOffset.UtcNow);
        return HookResult.Continue;
    }

    private HookResult OnBombPlanted(EventBombPlanted @event, GameEventInfo info)
    {
        if (IsRunning() && TryRealPlayer(@event.Userid, out var player))
            ObserveCapitalistReward(player!, EconomySource.BombPlantReward);
        return HookResult.Continue;
    }

    private HookResult OnBombDefused(EventBombDefused @event, GameEventInfo info)
    {
        if (IsRunning() && TryRealPlayer(@event.Userid, out var player))
            ObserveCapitalistReward(player!, EconomySource.BombDefuseReward);
        return HookResult.Continue;
    }

    private HookResult OnWeaponFire(EventWeaponFire @event, GameEventInfo info)
    {
        if (!IsCurrentRoundOngoing(Controller.Runtime.State) || !TryParticipant(@event.Userid, out var player))
            return HookResult.Continue;
        var seat = FindSeat(player!);
        if (seat?.AbilityId != "berserker" || !_roles.Berserker.IsUltimateActive(seat))
            return HookResult.Continue;
        var pawn = player!.PlayerPawn?.Value;
        var weapon = pawn?.WeaponServices?.ActiveWeapon.Value;
        if (pawn is not { IsValid: true } || weapon is not { IsValid: true }
            || !CounterStrikeRoleAdapterRules.MatchesFirearm(@event.Weapon ?? string.Empty, weapon.DesignerName,
                weapon.As<CEconEntity>().AttributeManager.Item.ItemDefinitionIndex))
            return HookResult.Continue;
        QueueBerserkerShot(player, pawn, weapon, seat);
        return HookResult.Continue;
    }

    private HookResult OnPlayerHurt(EventPlayerHurt @event, GameEventInfo info)
    {
        if (!IsRunning() || !TryParticipant(@event.Userid, out var victim)) return HookResult.Continue;
        var victimSeat = FindSeat(victim!);
        var actualHealthLoss = Math.Max(0, @event.DmgHealth);
        var roundOngoing = IsCurrentRoundOngoing(Controller.Runtime.State);
        if (roundOngoing && actualHealthLoss > 0)
        {
            if (victimSeat is not null) _roles.RecordActualHealthLoss(victimSeat, actualHealthLoss);
            if (_roleRegistry.IsEnabled("assassin") && TryParticipant(@event.Attacker, out var attacker)
                && FindSeat(attacker!) is { } attackerSeat && attackerSeat != victimSeat)
                _roles.Assassin.ObserveActualHealthDamage(attackerSeat, actualHealthLoss, DateTimeOffset.UtcNow);
        }
        if (victimSeat is null) return HookResult.Continue;
        if (IsCandidateDamageVictim(victim!))
        {
            _lastDamageByVictim.Remove(victimSeat.SeatId);
            return HookResult.Continue;
        }
        if (!_pendingDamage.TryGetValue(victimSeat.SeatId, out var queue) || queue.Count == 0)
            return HookResult.Continue;
        var prepared = queue.Dequeue();
        if (queue.Count == 0) _pendingDamage.Remove(victimSeat.SeatId);
        _damagePipeline.CompleteAfterEngine(prepared, actualHealthLoss, finalDeath: false);
        SynchronizeRolePlayer(victim!, victimSeat, restoreLedgerOnReconnect: false);
        if (_roleRegistry.IsEnabled("witch") && FindSeat(prepared.Context.AttackerSeatId) is { AbilityId: "witch" } witch
            && roundOngoing)
            _roles.Witch.ObserveHit(witch, victimSeat, actualHealthLoss, prepared.Context.PeriodicSourceId, DateTimeOffset.UtcNow);
        _lastDamageByVictim[victimSeat.SeatId] = prepared;
        return HookResult.Continue;
    }

    private HookResult OnPlayerDisconnect(EventPlayerDisconnect @event, GameEventInfo info)
    {
        var player = @event.Userid;
        if (player is null || !player.IsValid) return HookResult.Continue;
        var seat = FindSeat(player);
        if (seat is not null) SynchronizeRolePlayer(player, seat, restoreLedgerOnReconnect: false);
        Controller.Runtime.Disconnect(AbilityIdentity.KeyFor(player));
        if (seat is not null && _roles.GetPlayer(seat.SeatId) is { } rolePlayer)
        {
            rolePlayer.IsConnected = false;
            rolePlayer.IsAlive = false;
        }
        Controller.ScheduleCurrent();
        return HookResult.Continue;
    }

    private HookResult OnPlayerChat(EventPlayerChat @event, GameEventInfo info)
    {
        // 原生前缀已经通过 OnUltCommand / OnChargeCommand 执行过，不能再处理一次。
        var text = (@event.Text ?? string.Empty).Trim();
        if (!text.StartsWith('.') || CoreConfig.PublicChatTrigger.Contains(".") ||
            CoreConfig.SilentChatTrigger.Contains(".") ||
            !TryRealPlayer(Utilities.GetPlayerFromUserid(@event.Userid), out var player))
            return HookResult.Continue;
        if (text.Equals(".ult", StringComparison.OrdinalIgnoreCase))
            UseUltimate(player!);
        else if (text.Equals(".charge buy", StringComparison.OrdinalIgnoreCase))
            BuyCharge(player!);
        return HookResult.Continue;
    }

    internal void PrepareLocalWarmup(TimeSpan remaining)
    {
        if (LocalRoundAuthority && Controller.Runtime.State is { Lifecycle: AbilityRuntimeLifecycle.Running } state)
            PrepareIstaru(state.MatchId, remaining);
    }

    private void PrepareHostedWarmup()
    {
        // Hosted matches do not call the local provider. Observe only an armed
        // roster and the controller's actual warmup, never a sync/restore ACK.
        if (LocalRoundAuthority || Controller.Runtime.State is not
            { Lifecycle: AbilityRuntimeLifecycle.Armed, CurrentRoundKey: null } state
            || _istaruPreparation?.CanStart(state.MatchId) != true
            || CaotaiCupCoreAccess.TryGet() is not ICaotaiCupFormalMatch host
            || host.FormalMatch.ModeId != "ability"
            || host.FormalMatch.Snapshot.Stage != MatchStage.Warmup) return;

        var remaining = IstaruWarmup.HostedTime(state, host.FormalMatch.HeartbeatSnapshot, DateTimeOffset.UtcNow);
        if (remaining.HasValue) PrepareIstaru(state.MatchId, remaining.Value);
    }

    private void PrepareIstaru(string matchId, TimeSpan remaining)
    {
        if (_istaruPreparation?.CanStart(matchId) != true || _rewindWarmup.IsCancellationRequested) return;
        _istaruPreparation.Run(matchId, remaining);
    }

    private void OnTick()
    {
        if (!IsRunning())
        {
            if (_istaruPreparation is { Pending: true }) PrepareHostedWarmup();
            return;
        }
        TickIstaruCapture();
        TickCandidateRoles();
        foreach (var player in Utilities.GetPlayers())
        {
            if (!TryParticipant(player, out _) || !player.PawnIsAlive
                || player.PlayerPawn.Value is not { IsValid: true } pawn || FindSeat(player) is not { } seat) continue;
            if (seat.AbilityId == "assassin" && TryRealPlayer(player, out _))
                ObserveAssassinMovement(seat, pawn);
            if (seat.AbilityId == "berserker")
                ObserveBerserkerRecoil(pawn, seat);
        }
    }

    private HookResult OnTankJump(EventPlayerJump @event, GameEventInfo info)
    {
        if (!IsCurrentRoundOngoing(Controller.Runtime.State) || !TryParticipant(@event.Userid, out var player)
            || player is not { PawnIsAlive: true, PlayerPawn.Value: { IsValid: true, MoveType: MoveType_t.MOVETYPE_WALK } pawn }
            || pawn.WaterLevel != 0 || FindSeat(player) is not { AbilityId: "tank" } seat) return HookResult.Continue;

        var velocity = pawn.AbsVelocity;
        var multiplier = _roles.Tank.GetOwnJumpSpeedMultiplier(seat, DateTimeOffset.UtcNow);
        if (velocity.Z > 0 && multiplier < 1)
            pawn.Teleport(null, null, new CounterStrikeSharp.API.Modules.Utils.Vector(velocity.X, velocity.Y, (float)(velocity.Z * multiplier)));
        return HookResult.Continue;
    }

    private void OnChargeCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (player is null) return;
        if (info.ArgCount < 2 || !string.Equals(info.GetArg(1), "buy", StringComparison.OrdinalIgnoreCase))
        {
            CaotaiCupChat.PrintToChat(player, "用法：/charge buy");
            return;
        }
        BuyCharge(player);
    }

    internal void BuyCharge(CCSPlayerController player)
    {
        var seat = FindSeat(player);
        if (seat is not { IsConnected: true })
        {
            CaotaiCupChat.PrintToChat(player, "当前玩家未绑定异能比赛席位。");
            return;
        }
        SynchronizeRolePlayer(player, seat, restoreLedgerOnReconnect: false);
        var price = seat.NextChargePrice;
        var context = ReadChargePurchaseContext(player);
        var money = new CounterStrikeMoneyAccount(player);
        var result = _commands.BuyCharge(
            seat,
            context,
            money,
            () => Controller.FlushNowAsync().GetAwaiter().GetResult());
        if (_roles.GetPlayer(seat.SeatId) is { } rolePlayer)
            rolePlayer.Money = Math.Max(0, money.Balance);
        CaotaiCupChat.PrintToChat(player, result.Message);
        if (result.Ok) Controller.Hud.SetPrompt(seat.SeatId, $"购买充能 +1（-${price}）", DateTimeOffset.UtcNow);
    }

    internal ChargePurchaseContext ReadChargePurchaseContext(CCSPlayerController player)
    {
        var pawn = player.PlayerPawn?.Value;
        var buyTime = ManagedCvarScope.FindVariable("mp_buytime") switch
        {
            { Type: ConVarType.Float32 } cvar => cvar.As<float>().Value,
            { Type: ConVarType.Int32 } cvar => cvar.As<int>().Value,
            _ => 20f
        };
        var rules = ReadGameRules();
        return CreateBoundChargePurchaseContext(Controller.Runtime.State, player.PawnIsAlive,
            pawn is { IsValid: true, InBuyZone: true }, Server.CurrentTime, _freezeEndedAt ?? rules?.RoundStartTime,
            rules?.FreezePeriod == true, rules is not { WarmupPeriod: false, BuyTimeEnded: false }, buyTime);
    }

    private void OnUltCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (player is not null) UseUltimate(player);
    }

    private void OnAbilityHudToggleCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (!TryRealPlayer(player, out var realPlayer)) return;
        var seat = FindSeat(realPlayer!);
        if (seat is null)
        {
            CaotaiCupChat.PrintToChat(realPlayer!, "当前玩家未绑定异能比赛席位。");
            return;
        }

        var visible = Controller.Hud.ToggleVisibility(seat.SeatId);
        CaotaiCupChat.PrintToChat(realPlayer!, visible ? "异能屏幕 HUD 已开启。" : "异能屏幕 HUD 已关闭。");
    }

    private void UseUltimate(CCSPlayerController player)
    {
        var seat = FindSeat(player);
        if (seat is null)
        {
            CaotaiCupChat.PrintToChat(player, "当前玩家未绑定异能比赛席位。");
            return;
        }
        var context = CreateBoundUltimateContext(Controller.Runtime.State, player.PawnIsAlive);
        if (context.IsFormalPhase && context.IsAlive)
            SynchronizeAllOnlineRolePlayers();
        var result = _commands.UseUltimate(
            seat,
            context,
            () => Controller.FlushNowAsync().GetAwaiter().GetResult());
        if (result.Ok)
        {
            ApplyAllRolePlayers();
            if (seat.AbilityId == "berserker" && player.PlayerPawn.Value is { IsValid: true } pawn)
                ObserveBerserkerRecoil(pawn, seat);
            Controller.ScheduleCurrent();
        }
        CaotaiCupChat.PrintToChat(player, result.Message);
        if (!result.Ok) Controller.Hud.SetPrompt(seat.SeatId, result.Message, DateTimeOffset.UtcNow);
    }

    internal static AbilityUseContext CreateBoundUltimateContext(AbilityMatchState? state, bool isAlive) =>
        new(IsValidMatch: state?.Lifecycle == AbilityRuntimeLifecycle.Running,
            IsFormalPhase: IsCurrentRoundOngoing(state), IsSeatBound: true,
            IsAlive: isAlive, ProfessionConditionsValid: true);

    private HookResult OnPlayerTakeDamagePre(CCSPlayerPawn victimPawn, CTakeDamageInfo damageInfo)
    {
        if (!IsRunning() || victimPawn is not { IsValid: true } || damageInfo.Handle == _activeCandidateDamage) return HookResult.Continue;
        var victim = victimPawn.Controller.Value?.As<CCSPlayerController>();
        var attackerEntity = damageInfo.Attacker.Value;
        var attackerPawn = attackerEntity is { IsValid: true, DesignerName: "player" } playerEntity
            ? playerEntity.As<CCSPlayerPawn>() : null;
        var attacker = attackerEntity is { IsValid: true, DesignerName: "cs_player_controller" } controllerEntity
            ? controllerEntity.As<CCSPlayerController>() : attackerPawn?.Controller.Value?.As<CCSPlayerController>();
        var victimSeat = victim is null ? null : FindSeat(victim);
        if (victimSeat is null) return HookResult.Continue;
        var attackerSeat = attacker is null ? null : FindSeat(attacker);
        var damageDesignerName = ClassifyCandidateDamageSource(attackerSeat, damageInfo) ?? damageInfo.Ability.Value?.DesignerName
            ?? attackerPawn?.WeaponServices?.ActiveWeapon.Value?.DesignerName
            ?? string.Empty;
        var damageKind = ClassifyDamage(damageDesignerName);
        if (attackerSeat?.AbilityId is ("assassin" or "glass_cannon" or "snow_golem" or "utility_specialist") && damageKind == RoleDamageKind.Firearm
            && (damageInfo.BitsDamageType & (DamageTypes_t.DMG_BULLET | DamageTypes_t.DMG_BUCKSHOT)) == 0)
            damageKind = RoleDamageKind.Other;
        if (attackerSeat is not null)
        {
            SynchronizeRolePlayer(attacker!, attackerSeat, restoreLedgerOnReconnect: false);
        }
        SynchronizeRolePlayer(victim!, victimSeat, restoreLedgerOnReconnect: false);
        ObserveCandidateDamage(victim!, victimSeat, attacker, attackerSeat, damageKind, damageInfo);
        var prepared = _damagePipeline.Prepare(new DamageContext
        {
            AttackerSeatId = attackerSeat?.SeatId,
            VictimSeatId = victimSeat.SeatId,
            AttackerAbilityId = attackerSeat?.AbilityId,
            VictimAbilityId = victimSeat.AbilityId,
            OriginalDamage = damageInfo.Damage,
            WeaponType = damageDesignerName,
            RoleDamageKind = damageKind,
            FrontAngleDegrees = CalculateFrontAngle(victimPawn, attackerPawn),
            IsAirborne = victimSeat.AbilityId == "sky_courier" && IsAbilityAirborne(victimPawn),
            IsFallDamage = (damageInfo.BitsDamageType & DamageTypes_t.DMG_FALL) != 0,
            IsFullyInvincible = HasRewindProtection(victimSeat),
            IsValidEntity = true,
            IsFormalRound = true,
            IsEnemySource = attackerSeat is not null && attackerSeat.RosterTeam != victimSeat.RosterTeam,
            PeriodicSourceId = damageKind == RoleDamageKind.DamageOverTime ? $"dot:{damageInfo.Inflictor.Raw}:{damageDesignerName}" : null,
        });
        if (prepared.BlockedByInvincibility)
        {
            damageInfo.Damage = 0;
            return HookResult.Continue;
        }
        if (!prepared.Ok) return HookResult.Continue;
        if (_roles.GetPlayer(victimSeat.SeatId) is { TemporaryHealth: > 0 } temporaryTarget)
        {
            var absorption = _roles.Balance.AbsorbDamage(temporaryTarget, prepared.EngineDamage, isTrueDamage: false);
            prepared = prepared with { EngineDamage = absorption.RemainingLifeDamage };
            Controller.ScheduleCurrent();
        }
        damageInfo.Damage = prepared.EngineDamage;
        if (prepared.EngineDamage <= 0) return HookResult.Continue;
        if (!_pendingDamage.TryGetValue(victimSeat.SeatId, out var queue))
            _pendingDamage[victimSeat.SeatId] = queue = new Queue<DamagePreparation>();
        queue.Enqueue(prepared);
        return HookResult.Continue;
    }

    private void StartHudTimer()
    {
        Controller.Hud.Start();
        if (_hudTimer is not null) return;
        _hudTimer = _plugin.AddTimer(0.5f, RefreshHud, TimerFlags.REPEAT);
    }

    private void StopHudTimer()
    {
        _hudTimer?.Kill();
        _hudTimer = null;
        _standaloneHud.RemoveEntity();
    }

    public CombatAbilityView? ReadHud(CCSPlayerController player, bool includeHidden = false)
    {
        if (!IsRunning() || !TryRealPlayer(player, out var realPlayer)) return null;
        var seat = FindSeat(realPlayer!);
        if (seat is null || (!includeHidden && !Controller.Hud.IsVisible(seat.SeatId))) return null;
        var view = BuildHudSnapshot(seat);
        var status = view.IsReady && !realPlayer!.PawnIsAlive ? "等待复活" : view.ActiveStatus;
        return new(view.RoleName, view.ChargeLabel, status,
            view.CooldownLabel == "技能计时/CD：无" ? "" : view.CooldownLabel,
            view.CModelPreview, view.Prompt, view.ExtraDetails)
        {
            Effect = seat.Definition.ActiveDescription,
            ChargeRule = seat.Definition.ChargeRule
        };
    }

    private AbilityHudSnapshot BuildHudSnapshot(AbilitySeatState seat)
    {
        var now = DateTimeOffset.UtcNow;
        var role = _roles.GetPlayer(seat.SeatId);
        var intel = role is not null && seat.AbilityId == "commander"
            ? _roles.Commander.BuildHud(role, _roles.Players, now).Text : string.Empty;
        return Controller.Hud.BuildSnapshot(seat, now, _roles.ActiveHandlers.ContainsKey(seat.AbilityId),
            seat.Definition.CModelPreview, roleDetailsHtml: intel);
    }

    private void RefreshHud()
    {
        if (!IsRunning())
        {
            StopHudTimer();
            return;
        }
        foreach (var player in Utilities.GetPlayers())
        {
            if (!TryRealPlayer(player, out var realPlayer)) continue;
            var seat = FindSeat(realPlayer!);
            if (seat is null) continue;
            SynchronizeRolePlayer(realPlayer!, seat, restoreLedgerOnReconnect: false);
        }
        _roles.Tick();
        Controller.ScheduleCurrent();
        var standalone = !CaotaiCupModuleRegistry.Snapshot().Any(m => m.Owner is ICombatHudRenderer);
        if (!standalone && _standaloneHud.IsAlive) _standaloneHud.RemoveEntity();
        foreach (var player in Utilities.GetPlayers())
        {
            if (!TryRealPlayer(player, out var realPlayer)) continue;
            var seat = FindSeat(realPlayer!);
            if (seat is null)
            {
                if (standalone) _standaloneHud.Hide(realPlayer!);
                continue;
            }
            if (standalone)
            {
                if (Controller.Hud.IsVisible(seat.SeatId)) _standaloneHud.Render(realPlayer!, BuildHudSnapshot(seat));
                else _standaloneHud.Hide(realPlayer!);
            }
            ApplyMovement(realPlayer!, seat);
        }
    }

    private void BindCurrentPlayers(bool beginLife)
    {
        foreach (var player in Utilities.GetPlayers())
        {
            if (!TryParticipant(player, out var realPlayer)) continue;
            var seat = FindSeat(realPlayer!);
            if (seat is null) continue;
            var wasConnected = seat.IsConnected;
            Controller.Runtime.Reconnect(seat.CurrentSteamId);
            SynchronizeRolePlayer(realPlayer!, seat, restoreLedgerOnReconnect: !wasConnected);
            if (beginLife && realPlayer!.PawnIsAlive && Controller.Runtime.State?.CurrentRoundKey is { } roundKey)
                seat.BeginLife(roundKey);
            ApplyMovement(realPlayer!, seat);
        }
        Controller.ScheduleCurrent();
    }

    private void ApplyMovement(CCSPlayerController player, AbilitySeatState seat)
    {
        var pawn = player.PlayerPawn?.Value;
        if (pawn is not { IsValid: true }) return;
        var seatKey = AbilityIdentity.KeyFor(player);
        if (!_baselineVelocityBySteamId.TryGetValue(seatKey, out var baseline))
        {
            baseline = Math.Max(0.01f, pawn.VelocityModifier);
            _baselineVelocityBySteamId[seatKey] = baseline;
        }
        pawn.VelocityModifier = baseline * (float)Controller.Movement.GetCombined(seat.SeatId);
        Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_flVelocityModifier");
    }

    private void RestoreManagedMovement()
    {
        foreach (var player in Utilities.GetPlayers())
        {
            var pawn = player?.PlayerPawn?.Value;
            if (player is null || !player.IsValid || pawn is not { IsValid: true }) continue;
            if (!_baselineVelocityBySteamId.TryGetValue(AbilityIdentity.KeyFor(player), out var baseline)) continue;
            pawn.VelocityModifier = baseline;
            Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_flVelocityModifier");
        }
        _baselineVelocityBySteamId.Clear();
    }

    private void SynchronizeRolePlayer(
        CCSPlayerController player,
        AbilitySeatState seat,
        bool restoreLedgerOnReconnect)
    {
        if (_roles.GetPlayer(seat.SeatId) is null)
            _roles.BindSeats(Controller.Runtime.State is { } state
                ? state.Seats.Values
                : Enumerable.Empty<AbilitySeatState>());
        var rolePlayer = _roles.GetPlayer(seat.SeatId);
        if (rolePlayer is null) return;
        var pawn = player.PlayerPawn?.Value;
        rolePlayer.DisplayName = player.PlayerName;
        rolePlayer.IsConnected = seat.IsConnected;
        rolePlayer.IsAlive = player.PawnIsAlive;
        if (pawn is { IsValid: true })
        {
            rolePlayer.BaseHealth = Math.Max(0, pawn.Health);
            rolePlayer.RoleMaxHealth = Math.Max(1, pawn.MaxHealth);
            if (seat.AbilityId == "glass_cannon" && player.PawnIsAlive)
                EnforceGlassCannonHealth(player, pawn, rolePlayer);
            if (pawn.AbsOrigin is { } origin)
                rolePlayer.Position = new Vector3(origin.X, origin.Y, origin.Z);
            if (seat.AbilityId == "tank")
            {
                var seatKey = AbilityIdentity.KeyFor(player);
                var originalMax = rolePlayer.HasManagedHealthSnapshot
                    ? Math.Max(1, rolePlayer.RoleMaxHealth - 100)
                    : GetOrCaptureBaselineMaxHealth(player, pawn);
                _baselineMaxHealthBySteamId.TryAdd(seatKey, originalMax);
                _roles.Tank.PersistManagedHealth(rolePlayer, originalMax);
            }
        }
        var money = player.InGameMoneyServices;
        var ledger = new SeatEconomyLedger();
        if (restoreLedgerOnReconnect && seat.CrossRoundState.ContainsKey(SeatEconomyLedger.BalanceStateKey)
            && ledger.TryRestore(rolePlayer))
        {
            if (money is not null)
            {
                money.Account = rolePlayer.Money;
                Utilities.SetStateChanged(player, "CCSPlayerController", "m_pInGameMoneyServices");
            }
        }
        else if (money is not null)
        {
            ledger.ObserveBalance(rolePlayer, money.Account, GetMaximumMoney());
        }
        if (money is not null && seat.IsConnected && _pendingCapitalistAwards.TryGetValue((seat, _callbackGeneration), out var observation)
            && player.ActionTrackingServices?.MatchStats is { } stats)
            _pendingCapitalistAwards[(seat, _callbackGeneration)] = observation with { LastObservedKillReward = stats.KillReward };
    }

    private void ApplyRolePlayer(AbilityRolePlayer rolePlayer)
    {
        var player = Utilities.GetPlayers().FirstOrDefault(candidate =>
            candidate is { IsValid: true } && AbilityIdentity.KeyFor(candidate) == rolePlayer.Seat.CurrentSteamId);
        if (player is null) return;
        var pawn = player.PlayerPawn?.Value;
        if (pawn is { IsValid: true })
        {
            GetOrCaptureBaselineMaxHealth(player, pawn);
            var desiredMax = Math.Max(1, rolePlayer.RoleMaxHealth);
            WriteRoleHealth(pawn, desiredMax, Math.Clamp(rolePlayer.BaseHealth, 0, desiredMax));
        }
        var money = player.InGameMoneyServices;
        if (money is not null && money.Account != rolePlayer.Money)
        {
            money.Account = Math.Clamp(rolePlayer.Money, 0, GetMaximumMoney());
            Utilities.SetStateChanged(player, "CCSPlayerController", "m_pInGameMoneyServices");
        }
    }

    private void ConfirmSpawnHealth(CCSPlayerController player, AbilitySeatState seat, uint pawnHandle, int originalMax)
    {
        // The engine can write the spawned pawn's health again after the spawn event.
        Server.NextFrame(() =>
        {
            if (!IsRunning() || player is not { IsValid: true, PawnIsAlive: true }
                || player.PlayerPawn.Value is not { IsValid: true } pawn || pawn.EntityHandle.Raw != pawnHandle
                || !ReferenceEquals(FindSeat(player), seat) || _roles.GetPlayer(seat.SeatId) is not { } current)
                return;
            if (seat.AbilityId == "glass_cannon")
            {
                EnforceGlassCannonHealth(player, pawn, current);
                return;
            }
            if (!_roles.Tank.ReconcileSpawn(current, originalMax, pawn.Health, pawn.MaxHealth,
                    ReadGameRules()?.FreezePeriod == true)) return;
            WriteRoleHealth(pawn, current.RoleMaxHealth, current.BaseHealth);
        });
    }

    private void EnforceGlassCannonHealth(CCSPlayerController player, CCSPlayerPawn pawn, AbilityRolePlayer role)
    {
        var baseline = GetOrCaptureBaselineMaxHealth(player, pawn);
        var maximum = _roles.GlassCannon.GetRoleMaxHealth(role.Seat, baseline);
        role.RoleMaxHealth = maximum;
        role.BaseHealth = Math.Clamp(pawn.Health, 0, maximum);
        WriteRoleHealth(pawn, maximum, role.BaseHealth);
    }

    private static void WriteRoleHealth(CCSPlayerPawn pawn, int maximum, int health)
    {
        if (pawn.MaxHealth != maximum)
        {
            pawn.MaxHealth = maximum;
            Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iMaxHealth");
        }
        if (pawn.Health != health)
        {
            pawn.Health = health;
            Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iHealth");
        }
    }

    private void ApplyAllRolePlayers()
    {
        CounterStrikeRoleAdapterRules.ApplyValidEntities(
            _roles.Players,
            rolePlayer => rolePlayer.Seat.IsConnected,
            ApplyRolePlayer);
    }

    private void SynchronizeAllOnlineRolePlayers()
    {
        foreach (var player in Utilities.GetPlayers())
        {
            if (!TryParticipant(player, out var realPlayer)) continue;
            var seat = FindSeat(realPlayer!);
            if (seat is not null) SynchronizeRolePlayer(realPlayer!, seat, restoreLedgerOnReconnect: false);
        }
    }

    /// <summary>
    /// 把分配表的变化在回合开始时应用到运行中的席位：
    /// 新增者从 0 充能起算，被清除者回滚职业效果，改职业者重建状态但保留充能。
    /// </summary>
    private void ApplyPendingSeatChanges()
    {
        if (!_seatsDirty) return;
        _seatsDirty = false;
        if (Controller.Runtime.State is null) return;
        var config = SeatConfigProvider?.Invoke();
        if (config is null || !LocalRoundAuthority) return;

        var validation = ValidateRoleConfig(config);
        if (!validation.Ok)
        {
            Console.WriteLine($"[草台杯] 中途席位同步被拒绝：{validation.Message}");
            return;
        }

        var sync = Controller.Runtime.SynchronizeSeats(config.Seats);
        if (!sync.Ok)
        {
            Console.WriteLine($"[草台杯] 中途席位同步失败：{sync.Code}");
            return;
        }
        if (sync.Added.Count == 0 && sync.Removed.Count == 0 && sync.Updated.Count == 0) return;

        RestoreManagedMovement();
        RestoreManagedHealth();
        if (Controller.Runtime.State is { } state) _roles.BindSeats(state.Seats.Values);
        foreach (var player in Utilities.GetPlayers())
        {
            if (!TryParticipant(player, out var participant)) continue;
            var seat = FindSeat(participant!);
            if (seat is null) continue;
            SynchronizeRolePlayer(participant!, seat, restoreLedgerOnReconnect: false);
            ApplyMovement(participant!, seat);
        }
        ApplyAllRolePlayers();
        // Keep the original match identity. The runtime snapshot carries the current
        // local seats, just like a substitution, without rewriting a web confirmation.
        Controller.FlushNowAsync().GetAwaiter().GetResult();
        Console.WriteLine($"[草台杯] 中途席位已生效：新增 {sync.Added.Count}，移除 {sync.Removed.Count}，改职业 {sync.Updated.Count}。");
    }

    private int GetOrCaptureBaselineMaxHealth(CCSPlayerController player, CCSPlayerPawn pawn)
    {
        var seatKey = AbilityIdentity.KeyFor(player);
        if (!_baselineMaxHealthBySteamId.TryGetValue(seatKey, out var baseline))
        {
            baseline = Math.Max(1, pawn.MaxHealth);
            _baselineMaxHealthBySteamId[seatKey] = baseline;
        }
        return baseline;
    }

    private void RestoreManagedHealth()
    {
        foreach (var player in Utilities.GetPlayers())
        {
            var pawn = player?.PlayerPawn?.Value;
            if (player is null || !player.IsValid || pawn is not { IsValid: true }) continue;
            if (!_baselineMaxHealthBySteamId.TryGetValue(AbilityIdentity.KeyFor(player), out var baseline)) continue;
            pawn.MaxHealth = baseline;
            if (pawn.Health > baseline) pawn.Health = baseline;
            Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iMaxHealth");
            Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iHealth");
        }
        _baselineMaxHealthBySteamId.Clear();
    }

    private static RoleDamageKind ClassifyDamage(string designerName)
        => CounterStrikeRoleAdapterRules.ClassifyDamage(designerName);

    private static double CalculateFrontAngle(CCSPlayerPawn victim, CCSPlayerPawn? attacker)
    {
        if (attacker?.AbsOrigin is null || victim.AbsOrigin is null || victim.EyeAngles is null) return 180;
        return CounterStrikeRoleAdapterRules.CalculateFrontAngle(
            new Vector2(victim.AbsOrigin.X, victim.AbsOrigin.Y),
            victim.EyeAngles.Y,
            new Vector2(attacker.AbsOrigin.X, attacker.AbsOrigin.Y));
    }

    private void QueueCapitalistKillReward(CCSPlayerController player, AbilitySeatState seat, AbilityMatchState state)
    {
        if (player.ActionTrackingServices?.MatchStats is not { } stats || player.InGameMoneyServices is null)
            return;
        var key = (Seat: seat, Generation: _callbackGeneration);
        var total = stats.KillReward;
        if (!_pendingCapitalistAwards.TryAdd(key, new(total, total))) return;

        // A kill is paid after player_death. Batch same-frame deaths and read the engine's
        // kill-only counter, not the wallet delta (which can include other rewards or refunds).
        var round = state.CurrentRoundKey;
        var steamId = seat.CurrentSteamId;
        Server.NextFrame(() =>
        {
            if (!_pendingCapitalistAwards.Remove(key, out var observation)
                || key.Generation != _callbackGeneration || !ReferenceEquals(state, Controller.Runtime.State)
                || round != state.CurrentRoundKey || !seat.IsConnected || seat.CurrentSteamId != steamId
                || !player.IsValid || !ReferenceEquals(FindSeat(player), seat)
                || player.ActionTrackingServices?.MatchStats is not { } settledStats) return;
            var earned = observation.EarnedSince(settledStats.KillReward);
            if (earned > 0)
                ObserveCapitalistReward(player, EconomySource.KillReward, earned);
        });
    }

    private void ObserveCapitalistReward(CCSPlayerController player, EconomySource source, int? engineReward = null)
    {
        var seat = FindSeat(player);
        if (seat is not { AbilityId: "capitalist", IsConnected: true }
            || _roles.GetPlayer(seat.SeatId) is not { } rolePlayer) return;
        var services = player.InGameMoneyServices;
        if (services is null) return;
        var previous = rolePlayer.Money;
        if (engineReward is null && _pendingCapitalistAwards.TryGetValue((seat, _callbackGeneration), out var pending)
            && player.ActionTrackingServices?.MatchStats is { } stats)
        {
            previous = pending.BalanceBeforeOtherReward(previous, stats.KillReward);
            _pendingCapitalistAwards[(seat, _callbackGeneration)] = pending with { LastObservedKillReward = stats.KillReward };
        }
        rolePlayer.Money = Math.Max(0, services.Account);
        var maximumMoney = GetMaximumMoney();
        var bonus = engineReward is { } earned
            ? _roles.Capitalist.ApplyEngineRewardBonus(rolePlayer, earned, source, maximumMoney)
            : _roles.Capitalist.ApplyObservedRewardBonus(rolePlayer, previous, source, maximumMoney);
        if (bonus > 0)
        {
            services.Account = rolePlayer.Money;
            Utilities.SetStateChanged(player, "CCSPlayerController", "m_pInGameMoneyServices");
            Controller.ScheduleCurrent();
        }
        else
        {
            new SeatEconomyLedger().Synchronize(rolePlayer, maximumMoney);
        }
    }

    private string? ResolveRosterWinner(int winnerTeam)
    {
        if (winnerTeam is not ((int)CsTeam.Terrorist or (int)CsTeam.CounterTerrorist)) return null;
        var counts = new Dictionary<string, int>(StringComparer.Ordinal) { ["A"] = 0, ["B"] = 0 };
        foreach (var player in Utilities.GetPlayers())
        {
            if (!TryParticipant(player, out var realPlayer) || realPlayer!.TeamNum != winnerTeam) continue;
            var seat = FindSeat(realPlayer);
            if (seat is not null) counts[seat.RosterTeam]++;
        }
        if (counts["A"] == counts["B"]) return null;
        return counts["A"] > counts["B"] ? "A" : "B";
    }

    internal static ChargePurchaseContext CreateBoundChargePurchaseContext(AbilityMatchState? state, bool isAlive,
        bool isInBuyZone, float now, float? freezeEnd, bool frozen, bool buyClosed, float buySeconds) =>
        new(IsValidMatch: state?.Lifecycle == AbilityRuntimeLifecycle.Running, IsSeatBound: true,
            IsAlive: isAlive, IsBuyTime: IsCurrentRoundOngoing(state) && !buyClosed
                && (frozen || (freezeEnd is { } start && now >= start && now - start <= Math.Max(0f, buySeconds))),
            IsInBuyZone: isInBuyZone);

    private void RegisterUtilityShotSpread()
    {
        if (!_roleRegistry.IsEnabled("utility_specialist")) return;
        try
        {
            _utilityShotSpread = CounterStrikeUtilityShotSpread.Install(ShouldScaleUtilityShot);
            if (_utilityShotSpread is null)
                _plugin.Logger.LogWarning("当前引擎或 CounterStrikeSharp 版本未验收道具手强闪散布。");
        }
        catch (Exception exception)
        {
            _plugin.Logger.LogWarning(exception, "无法启用道具手强闪散布。");
        }
    }

    private void UnregisterUtilityShotSpread()
    {
        try { _utilityShotSpread?.Dispose(); }
        catch (Exception exception) { _plugin.Logger.LogWarning(exception, "无法卸载道具手强闪散布。"); }
        finally { _utilityShotSpread = null; }
    }

    private bool ShouldScaleUtilityShot(CCSWeaponBase weapon)
    {
        if (!IsCurrentRoundOngoing(Controller.Runtime.State) || !CaotaiCupDamageSources.IsGun(weapon.DesignerName)
            || weapon.OwnerEntity.Value is not { IsValid: true, DesignerName: "player" } owner) return false;
        var pawn = owner.As<CCSPlayerPawn>();
        var player = pawn.Controller.Value?.As<CCSPlayerController>();
        return TryParticipant(player, out var shooter) && shooter is { PawnIsAlive: true }
            && shooter.PlayerPawn.Raw == pawn.EntityHandle.Raw && FindSeat(shooter) is { } seat
            && _roles.UtilitySpecialist.IsFlashPenaltyActive(seat, DateTimeOffset.UtcNow);
    }

    private static int GetMaximumMoney() =>
        Math.Max(0, ConVar<int>.Find("mp_maxmoney")?.Value ?? 16_000);

    private bool IsRunning() => Controller.Runtime.State?.Lifecycle == AbilityRuntimeLifecycle.Running;

    /// <summary>按身份键（真人 SteamID / bot:名字）查找席位。</summary>
    internal AbilitySeatState? FindSeat(CCSPlayerController player) =>
        Controller.Runtime.State?.Seats.Values.FirstOrDefault(seat => seat.CurrentSteamId == AbilityIdentity.KeyFor(player));

    private AbilitySeatState? FindSeat(string? seatId) => seatId is not null
        && Controller.Runtime.State?.Seats.TryGetValue(seatId, out var seat) == true
            ? seat
            : null;

    private static bool TryRealPlayer(CCSPlayerController? player, out CCSPlayerController? result)
    {
        result = player;
        return player is { IsValid: true, IsBot: false } && player.SteamID != 0;
    }

    /// <summary>异能参与者：真人或 bot（bot 也占席位、吃职业效果），仅排除 HLTV 与无效实体。</summary>
    private static bool TryParticipant(CCSPlayerController? player, out CCSPlayerController? result)
    {
        result = player;
        return player is { IsValid: true } && !player.IsHLTV;
    }

    private static int ParseRoundSequence(string? roundKey)
    {
        if (roundKey is null) return 1;
        var tail = roundKey.Split('-').LastOrDefault();
        return int.TryParse(tail, out var parsed) ? Math.Max(1, parsed) : 1;
    }

    private static int? ResolveEngineRoundSequence()
    {
        try
        {
            var rules = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules")
                .FirstOrDefault()?.GameRules;
            return rules is null ? null : Math.Max(1, rules.TotalRoundsPlayed + 1);
        }
        catch
        {
            return null;
        }
    }

    private sealed class CounterStrikeMoneyAccount(CCSPlayerController player) : IMoneyAccount
    {
        public int Balance => player.InGameMoneyServices?.Account ?? 0;
        public bool TryDebit(int amount) => TrySet(Balance - amount);
        public bool TryCredit(int amount) => TrySet(Balance + amount);

        private bool TrySet(int value)
        {
            var services = player.InGameMoneyServices;
            if (services is null || value < 0) return false;
            services.Account = value;
            Utilities.SetStateChanged(player, "CCSPlayerController", "m_pInGameMoneyServices");
            return services.Account == value;
        }
    }

    private sealed class RoleAttackerDamageModifier(CounterStrikeAbilityRuntimeAdapter adapter) : IDamageMultiplier
    {
        public double Apply(DamageContext context)
        {
            var seat = adapter.FindSeat(context.AttackerSeatId);
            return seat is null ? 1 : adapter._roles.GetOutgoingDamageMultiplier(seat, context.RoleDamageKind, context.FrontAngleDegrees, context.WeaponType);
        }
    }

    private sealed class RoleMedicDamageReplacement(CounterStrikeAbilityRuntimeAdapter adapter) : IDamageReplacement
    {
        public double Apply(DamageContext context, double currentDamage)
        {
            var attacker = adapter.FindSeat(context.AttackerSeatId);
            var victim = adapter.FindSeat(context.VictimSeatId);
            if (attacker is null || victim is null) return currentDamage;
            var result = adapter._roles.ResolveMedicShot(
                attacker,
                victim,
                context.RoleDamageKind == RoleDamageKind.Firearm);
            if (!result.ReplacesFriendlyDamage) return currentDamage;
            if (result.Triggered && adapter._roles.GetPlayer(victim.SeatId) is { } healed)
                adapter.ApplyRolePlayer(healed);
            adapter.Controller.ScheduleCurrent();
            return 0;
        }
    }

    private sealed class RoleVictimDamageModifier(CounterStrikeAbilityRuntimeAdapter adapter) : IDamageMultiplier
    {
        public double Apply(DamageContext context)
        {
            var seat = adapter.FindSeat(context.VictimSeatId);
            return seat is null
                ? 1
                : adapter._roles.GetIncomingDamageMultiplier(
                    seat,
                    context.IsTrueDamage,
                    context.RoleDamageKind,
                    context.FrontAngleDegrees,
                    context.IsAirborne,
                    context.IsFallDamage);
        }
    }

    private sealed class NoopDamageEngine : IDamageEngine
    {
        public DamageEngineResult Apply(int damage, bool bypassArmor)
            => new(0, false);
    }
}
