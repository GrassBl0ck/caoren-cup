using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;

namespace CaorenCup.Gamemodes.Infection;

public sealed class InfectionConfig : BasePluginConfig
{
    public int GuardPercent { get; set; } = 25;
    public double RespawnSeconds { get; set; } = 2;
    public int InfectedHealth { get; set; } = 180;
    public double TerritoryExpansionSeconds { get; set; } = 18;
    public float TerritoryRadius { get; set; } = 144;
    public double SmallBoxIntervalSeconds { get; set; } = 25;
    internal bool AddonsValid => SmallBoxIntervalSeconds is >= 10 and <= 300;
    public double TerritoryWarningSeconds { get; set; } = 4;
    internal InfectionTerritoryTuning TerritoryTuning => new(TerritoryExpansionSeconds, TerritoryRadius, TerritoryWarningSeconds);
    internal InfectionTuning Tuning => new(GuardPercent, RespawnSeconds, InfectedHealth);
}

public sealed class InfectionPlugin : BasePlugin, ICaorenCupLocalGameModeProvider, IPluginConfig<InfectionConfig>, IWarmupParticipant
{
    private readonly InfectionMapPreparation _mapPreparation = new();
    private WarmupPlan? _preparation;
    public WarmupPlan Preparation => _preparation ??= new([InfectionRehearsal.Round, InfectionRehearsal.Hud, PrepareTerritory],
        typeof(InfectionPlugin), typeof(InfectionRuntime), typeof(InfectionEquipmentCss),
        typeof(InfectionNative), typeof(InfectionTerritoryEngine), typeof(InfectionHudSession),
        typeof(InfectionNativeC4), typeof(InfectionEventDirector), typeof(InfectionEquipmentRules),
        typeof(InfectionEventRuntime), typeof(InfectionEventSites), typeof(InfectionSettings),
        typeof(InfectionMapPreparation), typeof(InfectionTerritoryMap), typeof(InfectionNavigationFile),
        typeof(InfectionNavigationPolygons), typeof(InfectionNavigationSurface),
        typeof(InfectionSpawnTrace), typeof(InfectionLiveNavigation), typeof(InfectionTerritorySession));

    private void PrepareTerritory()
    {
        if (_unloading || !CanRunGameplay || _context?.GetCurrentMap() is not { } map) return;
        // Prime the managed graph and the real read-only topology checks. Never retain
        // a native area or trust the preview in place of the launch / spawn gates.
        var (graph, _) = _mapPreparation.Bind(ModuleDirectory, map);
        var rehearsal = new InfectionTerritorySession(graph, Config.TerritoryTuning, 0, new Random(291));
        rehearsal.Observe(20, () => new Dictionary<string, InfectionTerritoryPresence>(),
            _ => true, (_, _, _) => { }, _ => { });
    }

    private readonly InfectionRifleSelector _rifleSelector = new();
    private sealed record LoanFrame(GameModeRuntimeContext Owner, long Epoch);
    private LoanFrame? _loanFrame;

    private bool InLoanFrame(GameModeRuntimeContext owner) =>
        !_unloading && CanRunGameplay && _loanFrame is { } f && f.Epoch == _world.Epoch &&
        ReferenceEquals(f.Owner, owner) && ReferenceEquals(_context, owner) &&
        (_runtime?.Active == true || ReferenceEquals(_pendingStop?.Owner, owner)) &&
        InfectionNative.TryRules() is not null;

    private readonly InfectionSettings _settings = new(InfectionNative.BindCvar);
    private InfectionHud? _hud;
    private InfectionRoundId? _hudRound;
    private readonly List<InfectionHudPlayer> _hudPlayers = [];
    private sealed record HudPreview(InfectionHudRecipient Recipient, InfectionTerritorySide Territory,
        double StartedAt, InfectionTerritorySide? CaptureTarget)
    {
        internal double Until => StartedAt + 20;
    }
    private HudPreview? _hudPreview;
    private readonly InfectionCurtainPreview _wallPreview = new();
    private bool _warnedHudRead;
    private InfectionEquipmentCss? _equipment;
    private InfectionEquipmentCssHooks? _equipmentHooks;
    private InfectionReloadCss? _reload;
    private InfectionSupply? _supply;
    private InfectionEventRuntime? _events;
    private const double StopSettlementSeconds = 3;
    private bool NativeEquipmentSettled => _equipment?.LoansSettled != false && _reload?.Quiescent != false;
    private static readonly GameModeResult StopPending =
        GameModeResult.Ok("正在等装备和换弹状态恢复，完成后会自动停用。") with { Pending = true };

    private sealed record PendingStop(GameModeRuntimeContext Owner, double Deadline)
    {
        internal GameModeResult? Completion { get; set; }
    }

    private PendingStop? _pendingStop;
    private bool _inStopWork;
    private bool _unloading;
    private InfectionRuntime? _runtime;
    private InfectionNative? _native;
    private InfectionTerritoryAddons? _territory;
    private GameModeRuntimeContext? _context;
    private readonly InfectionWorldPhase _world = new();
    private readonly HashSet<uint> _deferredDisconnects = [];
    private bool _deferStop;
    private bool _epochStop;
    private bool CanRunGameplay => _world.Live && !_epochStop;
    private bool CanReloadNative() => !_unloading && CanRunGameplay && InfectionNative.TryRules() is not null;
    private bool _checkC4;

    private readonly InfectionC4Map _c4Map = new();

    public override string ModuleName => "Caotai Cup 生化（领地首测）";
    public override string ModuleVersion => "2.10.0";
    public override string ModuleAuthor => "GrassBl0ck + AI";
    public InfectionConfig Config { get; set; } = new();
    public void OnConfigParsed(InfectionConfig config) => Config = config;

    public GameModeDescriptor Descriptor => InfectionModePolicy.Descriptor;

    public override void Load(bool hotReload)
    {
        // The registered death and damage fences also run in other modes.
        // Compile their wrappers without invoking a single equipment operation.
        new WarmupPlan([], typeof(InfectionPlugin))
            .LimitTo(typeof(InfectionPlugin), nameof(Load), nameof(OnDamage)).PrepareImmediately();
        _hud = CreateHud();
        Action gameplayTick = Tick;
        RegisterListener<Listeners.OnTick>(() => GuardGameplay(gameplayTick));
        RegisterListener<Listeners.OnClientConnect>((slot, _, _) => GuardGameplay(() => HudOnly(() => _hud?.ForgetSlot(slot, Server.EngineTime))));
        RegisterListener<Listeners.OnServerPreWorldUpdate>(BeforeWorldUpdate);
        _reload = new(raw => _equipment?.OwnsReloadTransferWeapon(raw) == true, InfectionReloadCss.IsolatedTrace());
        _reload.Attach(this, CanReloadNative, InfectionNative.TryRules, () => _runtime, Guard);
        RegisterListener<Listeners.OnServerPrecacheResources>(m =>
        {
            if (InfectionRifleSelector.HasAsset()) m.AddResource(InfectionRifleSelector.Asset);
            foreach (var side in Enum.GetValues<InfectionTerritorySide>())
                m.AddResource(InfectionCurtainEntities.Model(side));
        });
        RegisterListener<Listeners.OnUpdateWhenNotInGame>(_ =>
        {
            // Loading is stronger than a non-simulating (possibly paused) frame. Once
            // the owned world is leaving, even a late true sample cannot reopen its epoch.
            bool wasLive = _world.Live;
            if (_context is not null && !_epochStop) _world.MapEnded();
            else _world.Suspend();
            _reload?.Suspend();
            if (wasLive) TraceFence("loading");
        });
        RegisterListener<Listeners.CheckTransmit>(list =>
        {
            _wallPreview.Filter(list, Server.EngineTime, CanRunGameplay && _context is null);
            if (CanRunGameplay) _events?.CheckTransmit(_runtime?.Round, Server.EngineTime, list);
        });
        RegisterListener<Listeners.OnMapStart>(map =>
        {
            EquipmentMapStarted();
            _c4Map.Prepare(map, Server.GameDirectory, ModuleDirectory, OperatingSystem.IsLinux());
        });
        RegisterListener<Listeners.OnMapEnd>(() =>
        {
            _world.MapEnded();
            _mapPreparation.Clear();
            _preparation = null;
            _c4Map.Clear();
            _hudPreview = null;
            _wallPreview.ForgetMap();
            _reload?.ForgetMap();
            TraceFence("map_end");
        });
        if (hotReload && OperatingSystem.IsLinux()) _c4Map.Prepare(Server.MapName, Server.GameDirectory, ModuleDirectory, linux: true);
        RegisterListener<Listeners.OnClientDisconnect>(slot => Guard(() => OnDisconnect(slot)));
        // Loan fences precede the existing round/C4/runtime reactions, including while stop owns the adapter.
        RegisterEventHandler<EventRoundStart>((_, _) => LoanBoundary(() => _equipment?.InvalidateAllLoans("round_start")), HookMode.Pre);
        RegisterEventHandler<EventPlayerSpawn>((ev, _) => LoanBoundary(() => InvalidateLoanEvent(() => ev.Userid, "player_spawn")), HookMode.Pre);
        RegisterEventHandler<EventPlayerDeath>((ev, _) => LoanBoundary(() => InvalidateLoanEvent(() => ev.Userid, "player_death")), HookMode.Pre);
        RegisterEventHandler<EventPlayerTeam>((ev, _) => LoanBoundary(() =>
        {
            // The native event can arrive before Controller.Team or Pawn.TeamNum is updated.
            if (InfectionLoanLife.TeamEventEndsGuardLife(ev.Oldteam, ev.Team, (int)CsTeam.CounterTerrorist, ev.Disconnect))
                InvalidateLoanEvent(() => ev.Userid, "player_team");
        }), HookMode.Pre);
        RegisterEventHandler<EventRoundStart>((_, _) => Event(() =>
        {
            if (_runtime?.Active != true || InfectionNative.Rules().WarmupPeriod) return;
            ClearRoundChecks();
            _settings.Verify();
            _checkC4 = true;
            _native?.Prune();
            _runtime.NativeRoundStarted(Server.TickCount);
        }));
        RegisterEventHandler<EventRoundEnd>((_, _) => Event(() =>
        {
            ClearRoundChecks();
            _runtime?.NativeRoundEnded(Server.EngineTime);
        }));
        RegisterEventHandler<EventPlayerDeath>((ev, _) => Event(() =>
        {
            if (!InfectionNative.IsHuman(ev.Userid)) return;
            uint? attacker = InfectionNative.IsHuman(ev.Attacker) ? ev.Attacker!.EntityHandle.Raw : null;
            int tick = Server.TickCount;
            var cause = _events?.OwnsDeath(tick, ev.Userid!.PlayerPawn.Raw, ev.Weapon, ev.Attacker is { IsValid: true }) == true
                ? InfectionKillCause.Event : InfectionCombat.Classify(ev.Weapon);
            _runtime?.Death(tick, Server.EngineTime, ev.Userid!.EntityHandle.Raw,
                cause == InfectionKillCause.Event ? null : attacker, cause);
        }));
        RegisterEventHandler<EventPlayerTeam>((ev, _) => Event(() => CheckTeam(ev.Userid)));
        RegisterEventHandler<EventPlayerConnectFull>((ev, _) => Event(() =>
        {
            if (_runtime?.TeamsLocked != true || !InfectionNative.IsHuman(ev.Userid)) return;
            CheckTeam(ev.Userid);
            CaorenCupChat.PrintToChat(ev.Userid!, "生化回合已开打，请先观战；回合结束后可正常选队。");
        }));
        RegisterEventHandler<EventItemPickup>((ev, _) => Event(() =>
        {
            if (_runtime?.Active != true) return;
            if (ev.Item is "c4" or "weapon_c4") _checkC4 = true;
        }));
        RegisterListener<Listeners.OnPlayerButtonsChanged>((p, pressed, _) => GuardGameplay(() => CheckProtectionInput(p, pressed)));
        RegisterListener<Listeners.OnPlayerTakeDamagePre>(OnDamage);
        RegisterEventHandler<EventWeaponFire>((ev, _) => Event(() => CheckProtectionInput(ev.Userid, PlayerButtons.Attack)));
        AddCommand("css_infectionhud", "单人生化领地角边预览", PreviewTerritoryHud);
        AddCommandListener("jointeam", OnJoinTeam, HookMode.Pre);
        _equipmentHooks = new(this, () => _equipment, () => _context is not null, () => CanRunGameplay, GuardGameplay);
        try
        {
            _equipmentHooks.Attach();
            CaorenCupGameModeRegistry.Register(this);
        }
        catch
        {
            DetachHooks();
            throw;
        }
    }

    public override void Unload(bool hotReload)
    {
        if (_unloading) return;
        _unloading = true;
        _pendingStop = null; // No future ticks may be needed to finish unloading.
        _reload?.Suspend();
        _c4Map.Clear();
        try
        {
            AbortLiveMode();
            if (_equipment is { LoansSettled: false })
                Logger.LogError("{Tag} 强制卸载时装备仍待原生确认；先停模式并确认清理再热更。", CaorenCupChat.Tag);
            if (_reload is { Quiescent: false })
                Logger.LogError("{Tag} 强制卸载时换弹状态还没恢复；先停模式并确认清理再热更。", CaorenCupChat.Tag);
        }
        finally
        {
            try { DetachHooks(); }
            finally { CaorenCupGameModeRegistry.Unregister(this); }
        }
    }

    public GameModeResult ValidateStart(GameModeStartRequest request, GameModeRuntimeContext context)
    {
        if (!InfectionRifleSelector.HasAsset())
            return GameModeResult.Fail("生化选枪服务器资源缺失。");
        if (!CanRunGameplay) return GameModeResult.Fail("当前地图尚未模拟或仍待停用，请稍后开局。");
        if (!NativeEquipmentSettled) return GameModeResult.Fail("装备清理尚未确认，请先完成停用。");
        var result = InfectionModePolicy.Validate(request, context.GetCurrentMap(), Config.Tuning);
        if (!result.Success) return result;
        if (!Config.TerritoryTuning.IsValid || !Config.AddonsValid) return GameModeResult.Fail("生化领地或补给配置无效。");
        // Core checks readiness before stopping the waiting mode. Deathmatch still owns reserve ammo here.
        InfectionEquipmentCss.VerifyAmmoMode(CaorenCupCoreAccess.TryGet()?.GameModes.RunningWaitingMode?.Id);
        _settings.Validate();
        InfectionNative.CheckSpawns();
        return result;
    }

    public GameModeResult OnWarmupStarted(GameModeRuntimeContext context)
    {
        // Core has applied the common and Infection presets. The provider still verifies
        // its required gameplay invariants before the first live round.
        if (!CanRunGameplay) return GameModeResult.Fail("当前地图尚未模拟，不能启动生化热身。");
        // The waiting mode has now stopped. Reject any remaining override before applying infection settings.
        InfectionEquipmentCss.VerifyAmmoMode();
        _context = context;
        _c4Map.EnsurePrepared(context.GetCurrentMap(), Server.GameDirectory, ModuleDirectory, OperatingSystem.IsLinux());
        _settings.Apply();
        // Local modes own their warmup; mirror the same countdown reported by Core.
        context.ExecuteServerCommand($"mp_warmuptime {context.WarmupSeconds}");
        return GameModeResult.Ok("生化领地首测正在热身。");
    }

    public GameModeResult OnLiveStarted(GameModeRuntimeContext context)
    {
        if (!CanRunGameplay) return GameModeResult.Fail("当前地图尚未模拟，不能开始生化回合。");
        if (_equipment is { LoansSettled: false }) return GameModeResult.Fail("旧回合装备尚待原生确认。");
        _context = context;
        var map = context.GetCurrentMap();
        if (map is null || !InfectionModePolicy.SupportsCurrentMap(map)) return GameModeResult.Fail("生化首测地图已变更。");
        if (!Config.Tuning.IsValid || !Config.TerritoryTuning.IsValid || !Config.AddonsValid)
            return GameModeResult.Fail("生化首测配置无效。");
        InfectionEquipmentCss.VerifyAmmoMode();
        _settings.Verify();
        InfectionNative.CheckSpawns();
        var tuning = Config.Tuning;
        _native = new(tuning);
        _territory = new(ModuleDirectory, Config.TerritoryTuning,
            (message, ex) => Logger.LogWarning(ex, "{Tag} {InfectionTerritory}", CaorenCupChat.Tag, message), _mapPreparation);
        _events?.RequireClean();
        var events = _events = new(LiveSide, _c4Map, Logger);
        try
        {
            _mapPreparation.Bind(ModuleDirectory, map);
            events.VerifyMapSites();
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "{Tag} 生化地图预检失败：{Map}", CaorenCupChat.Tag, map);
            return GameModeResult.Fail($"{map} 地图预检失败：{ex.GetBaseException().Message}");
        }
        var equipment = _equipment = new InfectionEquipmentCss(_native, id => _runtime?.Side(id) ?? InfectionSide.Observer,
            _territory.PurifyNearby, nativeBuy: true,
            transfer: new InfectionEquipmentCssWeaponTransfer(new InfectionEquipmentCssWorldInventory()),
            nativeMolotovDamageConfigured: true)
        {
            LoanTrace = message => Logger.LogInformation("{Tag} {Equipment}", CaorenCupChat.Tag, message),
            IsLive = life => LiveSide(life.Player, life.Pawn) == life.Side,
            RifleSelector = _rifleSelector,
            BeforeReloadWeaponPark = (actor, raw) => _reload?.BeforeTransfer(actor, raw),
            InNativeLoanFrame = () => InLoanFrame(context),
            AcceptingLoanRound = () => InLoanFrame(context) && !_inStopWork && _pendingStop is null &&
                InfectionNative.TryRules() is { WarmupPeriod: false } && _runtime is { Active: true, Round: { } round } &&
                round.IsOpenAt(Server.EngineTime) ? round.Identity : null,
            RoundAccepting = () => _runtime?.Round is { } round && round.IsOpenAt(Server.EngineTime),
            ReloadDurationFactor = life => life.Side == InfectionSide.Guard && LiveSide(life.Player, life.Pawn) == InfectionSide.Guard &&
                _runtime?.Round is { } round && round.IsOpenAt(Server.EngineTime) ? round.GuardReloadDurationFactor : 1f
        };
        var supply = _supply = new(equipment.Policy, new InfectionSupplyNative(_territory,
            (id, ex) => Logger.LogWarning(ex, "{Tag} 生化补给箱 {Box} 操作失败", CaorenCupChat.Tag, id)), Config.SmallBoxIntervalSeconds);
        _runtime = new(_native, _native, equipment.Policy, tuning, ids => Random.Shared.Shuffle(ids), _territory)
        {
            WaitingForFirstGuide = () => CaorenCupFirstRoundGuideAccess.TryGet()?.HoldsRoundPresentation("infection") == true,
            RoundOpened = round =>
            {
                events.RequireClean();
                equipment.Open(round);
                supply.Open(round.Identity);
            },
            RoundClosing = CloseRoundModules,
            PlayerExited = raw =>
            {
                _reload?.PlayerExited(raw);
                equipment.Policy.Leave(raw);
            },
            Assigned = () => CaorenCup.Contracts.MatchJournal.Record("infection", "", "分队完成", 0),
            Converted = (victim, killer) =>
            {
                if (InfectionNative.Controller(victim) is { } target)
                    CaorenCup.Contracts.MatchJournal.Record("infection", target.SteamID.ToString(), "被感染", 1);
                if (killer is uint raw && InfectionNative.Controller(raw) is { } actor)
                    CaorenCup.Contracts.MatchJournal.Record("infection", actor.SteamID.ToString(), "感染", 1);
            },
            EffectiveKill = raw =>
            {
                equipment.Policy.EffectiveKill(raw);
                if (InfectionNative.Controller(raw) is { } player)
                    CaorenCup.Contracts.MatchJournal.Record("infection", player.SteamID.ToString(), "有效击杀", 1);
            }
        };
        _runtime.Start();
        return GameModeResult.Ok("生化领地首测已就绪，至少 3 名真人选队后显示首回合指引。");
    }

    public GameModeResult OnStopped(GameModeRuntimeContext context)
    {
        if (_inStopWork) return GameModeResult.Fail("生化清理回调不能重复进入。");
        if (!_world.Live)
        {
            _deferStop = _context is not null;
            return _deferStop
                ? GameModeResult.Ok("等待地图可用后自动停用。") with { Pending = true }
                : GameModeResult.Ok("生化领地首测已停止。");
        }
        _inStopWork = true;
        try { return _epochStop ? FinishStop([]) : StopMode(); }
        finally { _inStopWork = false; }
    }

    private GameModeResult StopMode()
    {
        if (!_unloading && _pendingStop is { } pending)
        {
            if (pending.Completion is not { } completion) return StopPending;
            _pendingStop = null;
            return completion.Success ? FinishStop([]) : completion;
        }
        _pendingStop = null;
        var failures = new List<Exception>();
        var runtime = _runtime;
        ClearRoundChecks();
        bool hadRound = runtime?.Round is not null;
        try { if (runtime is not null) runtime.Stop(); else _territory?.Close(); }
        catch (Exception ex) { failures.Add(ex); }
        finally { _runtime = null; }
        if (!hadRound)
        {
            try { CloseRoundModules(); }
            catch (Exception ex) { failures.Add(ex); }
        }
        try { _events?.RequireClean(); }
        catch (Exception ex) { failures.Add(ex); }
        if (!NativeEquipmentSettled)
        {
            if (failures.Count != 0) return StopFailed(new AggregateException(failures));
            if (!_unloading &&
                _context is { RequestStop: not null } owner)
            {
                // First native attempt runs inside a simulating world update. Never
                // request another Core stop from inside this OnStopped call.
                _pendingStop = new(owner, Server.EngineTime + StopSettlementSeconds);
                return StopPending;
            }
            return UnsettledLoans();
        }
        return FinishStop(failures);
    }

    private static GameModeResult UnsettledLoans() =>
        GameModeResult.Fail("装备仍待原生清理；请检查服务器日志后重试停用。");

    private GameModeResult StopFailed(Exception error)
    {
        Logger.LogError(error, "{Tag} 生化首测清理未完成", CaorenCupChat.Tag);
        return GameModeResult.Fail("生化回调已停止，但部分状态尚未恢复，请重试停止并检查服务器日志。");
    }

    private GameModeResult FinishStop(List<Exception> failures)
    {
        try { _native?.RestorePlayers(mapEnding: false); }
        catch (Exception ex) { failures.Add(ex); }
        try { _settings.Restore(); }
        catch (Exception ex) { failures.Add(ex); }
        if (failures.Count != 0) return StopFailed(new AggregateException(failures));
        _equipment = null;
        _supply = null;
        // Keep the stopped event relay filtering any deferred Insight removals.
        _native = null;
        _territory = null;
        _context = null;
        _deferredDisconnects.Clear();
        _epochStop = _deferStop = false;
        return GameModeResult.Ok("生化领地首测已停止。");
    }

    public void HandleCommand(IReadOnlyList<string> args, ActiveGameModeState state, Action<string> reply)
    {
        if (args.Count == 0 || args[0].Equals("status", StringComparison.OrdinalIgnoreCase))
        {
            var round = _runtime?.Deadline is double deadline
                ? $"本回合剩余 {Math.Max(0, (int)Math.Ceiling(deadline - Server.EngineTime))} 秒，有效击杀 {_runtime.Kills}。"
                : "当前没有进行中的生化回合。";
            reply($"生化领地首测：{round}");
        }
        else reply("用法：/gm infection status。开停由统一模式入口控制。");
    }

    private HookResult OnJoinTeam(CCSPlayerController? player, CommandInfo _)
    {
        if (!CanRunGameplay || _runtime?.TeamsLocked != true || !InfectionNative.IsHuman(player)) return HookResult.Continue;
        CaorenCupChat.PrintToChat(player!, "生化回合中不能自行转队，回合结束后可正常选队。");
        return HookResult.Handled;
    }

    private void OnDisconnect(int slot)
    {
        if (_hudPreview?.Recipient.Slot == slot) _hudPreview = null;
        bool gameplay = CanRunGameplay;
        uint? disconnected = null;
        try { disconnected = _native?.ForgetDisconnected(slot, allowSlotLookup: gameplay); }
        finally { InvalidateDisconnected(slot, disconnected); }
        if (!gameplay)
        {
            // A pause can end on this same map. Defer only the old ID, never a slot lookup.
            if (disconnected is uint id) _deferredDisconnects.Add(id);
            return;
        }
        HudOnly(() => _hud?.ForgetSlot(slot, Server.EngineTime));
        if (disconnected is uint raw) CompleteDisconnect(raw);
    }

    private void CompleteDisconnect(uint id)
    {
        if (_runtime?.Active == true) _runtime.Disconnected(Server.TickCount, Server.EngineTime, id);
    }

    private void CheckTeam(CCSPlayerController? player)
    {
        if (!InfectionNative.IsHuman(player)) return;
        if (_runtime?.TeamsLocked == true) _runtime.TeamChanged(player!.EntityHandle.Raw);
        else if (_runtime?.Active == true) _native?.ObserveFreeTeamChange(player!);
    }

    private void Tick()
    {
        if (_unloading || _inStopWork) return;
        double now = Server.EngineTime;
        try { _wallPreview.Expire(now, _context is null); }
        catch (Exception ex) { ReportHudFailure(ex); }
        if (_runtime is not { Active: true } runtime)
        {
            try { RefreshIdleHud(now); }
            catch (Exception ex) { ReportHudFailure(ex); }
            return;
        }
        if (_checkC4)
        {
            _checkC4 = false;
            InfectionNative.RemoveC4();
        }
        if (runtime.Round is not null || NativeEquipmentSettled)
            runtime.Pulse(Server.TickCount, now);
        if (runtime.Round is { } round && round.IsOpenAt(now))
        {
            _equipment?.Pulse();
        }
        _events?.AfterPulse(runtime.Round, now);
        try { RefreshHud(runtime, now); }
        catch (Exception ex) { ReportHudFailure(ex); }
    }

    private void PulsePendingStop(PendingStop pending, double now)
    {
        if (!ReferenceEquals(_context, pending.Owner))
        {
            _pendingStop = null;
            return;
        }
        _inStopWork = true;
        try
        {
            if (now >= pending.Deadline)
                pending.Completion = GameModeResult.Fail("等待装备和换弹清理超时，请检查后重试停用。");
            else
            {
                _equipment?.PulseLoanSettlement();
                if (NativeEquipmentSettled) pending.Completion = GameModeResult.Ok(string.Empty);
            }
        }
        catch (Exception ex) { pending.Completion = StopFailed(ex); }
        finally { _inStopWork = false; }

        if (pending.Completion is null) return;
        // Core has already returned Stopping. Only this owning context may finish it.
        try { RequestOwnedStop(pending.Owner); }
        finally { _pendingStop = null; } // Also disarm if Core rejects the old context.
    }

    private void RefreshHud(InfectionRuntime runtime, double now)
    {
        if (_hud is not { } hud) return;
        var round = runtime.Round;
        var payload = InfectionHudRelay.Round(round, now, _events?.GetHud(round, now));
        if (payload is null)
        {
            _hudRound = null;
            hud.Pulse(now, null, []);
            return;
        }
        if (!ReferenceEquals(_hudRound, round!.Value.Identity))
        {
            hud.StartRound(now);
            _hudRound = round.Value.Identity;
        }
        var players = _hudPlayers;
        players.Clear();
        foreach (var player in Utilities.GetPlayers())
        {
            if (!InfectionNative.IsHuman(player) || player.Connected != PlayerConnectedState.Connected) continue;
            var id = player.EntityHandle.Raw;
            var side = (int)player.Team <= (int)CsTeam.Spectator
                ? InfectionSide.Observer : runtime.Side(id);
            double? protection = null;
            InfectionTerritoryState? territory = null;
            if (side is InfectionSide.Guard or InfectionSide.Infected &&
                player.PlayerPawn.Value is { IsValid: true } pawn &&
                runtime.IsLivePawn(id, pawn.EntityHandle.Raw, out _))
            {
                if (side == InfectionSide.Infected)
                    protection = _territory?.ProtectionSeconds(pawn.EntityHandle.Raw, now);
                territory = _territory?.HudTerritory(player.Slot, pawn, now);
            }
            int blend = territory is { CaptureTarget: { } target } state &&
                (side == InfectionSide.Guard ? target == InfectionTerritorySide.CT : target == InfectionTerritorySide.T)
                ? InfectionHudRelay.Blend(target, state.CaptureProgress) : 0;
            players.Add(InfectionHudRelay.Player(new(player.Slot, id), side, protection, territory?.Owner, blend));
        }
        hud.Pulse(now, payload, players);
    }

    private void PreviewTerritoryHud(CCSPlayerController? player, CommandInfo command)
    {
        if (player is null || !InfectionNative.IsHuman(player) ||
            !AdminManager.PlayerHasPermissions(player, "@css/root"))
        {
            CaorenCupChat.Reply(player, "此指令仅供已进服的服务器管理员使用。");
            return;
        }

        var action = command.ArgCount == 2 ? command.GetArg(1).ToLowerInvariant() : string.Empty;
        var recipient = new InfectionHudRecipient(player.Slot, player.EntityHandle.Raw);
        if (action == "off")
        {
            if (_hudPreview?.Recipient == recipient) StopHud();
            HudOnly(() => _wallPreview.StopFor(recipient.ControllerHandle));
            CaorenCupChat.Reply(player, "四角预览已关闭。");
            return;
        }

        if (action is "wall" or "wallgreen")
        {
            if (!CanRunGameplay || _context is not null)
            {
                CaorenCupChat.Reply(player, "请在地图加载完成、未开启生化比赛时预览。");
                return;
            }

            string message = "请站在空地上朝前看，或等另一位管理员的预览结束。";
            try
            {
                bool green = action == "wallgreen";
                var ownedSide = green ? InfectionTerritorySide.CT : InfectionTerritorySide.T;
                if (_wallPreview.Show(player, Server.EngineTime, ownedSide))
                    message = $"透明墙已在前方预览 20 秒：近侧灰，走到另一侧回看是{(green ? "绿" : "红")}。";
            }
            catch (Exception error)
            {
                Logger.LogWarning(error, "{Tag} 无法创建透明墙预览。", CaorenCupChat.Tag);
                message = "未能显示透明墙，请检查本地图是否已挂载新版工坊资源。";
            }
            CaorenCupChat.Reply(player, message);
            return;
        }

        var territory = action switch
        {
            "green" => InfectionTerritorySide.CT,
            "red" => InfectionTerritorySide.T,
            "gray" => InfectionTerritorySide.Neutral,
            "capturered" => InfectionTerritorySide.CT,
            "capturegreen" => InfectionTerritorySide.T,
            _ => (InfectionTerritorySide?)null,
        };
        if (territory is null)
        {
            CaorenCupChat.Reply(player, "用法：/infectionhud green | red | gray | capturered | capturegreen | wall | wallgreen | off");
            return;
        }

        if (!CanRunGameplay || _hud is not { } hud || _context is not null)
        {
            CaorenCupChat.Reply(player, "请在地图加载完成、未开启生化比赛时预览。");
            return;
        }

        var now = Server.EngineTime;
        if (_hudPreview is { } preview && preview.Until > now && preview.Recipient != recipient)
        {
            CaorenCupChat.Reply(player, "另一位管理员正在预览，请稍后重试。");
            return;
        }

        if (_hudPreview?.Recipient != recipient) hud.StartRound(now);
        InfectionTerritorySide? target = action switch
        {
            "capturered" => InfectionTerritorySide.T,
            "capturegreen" => InfectionTerritorySide.CT,
            _ => null,
        };
        _hudPreview = new(recipient, territory.Value, now, target);
        HudOnly(() => RefreshIdleHud(now));
        if (target is not null)
        {
            CaorenCupChat.Reply(player, "预览开始：稍等片刻，四角会在 1 秒内变成夺取方颜色。");
            return;
        }
        var name = territory switch
        {
            InfectionTerritorySide.CT => "守卫区（绿）",
            InfectionTerritorySide.T => "感染区（红）",
            _ => "未占领区（灰）",
        };
        CaorenCupChat.Reply(player, $"已切换到{name}预览，20 秒后自动关闭。");
    }

    private void RefreshIdleHud(double now)
    {
        if (_hudPreview is { } preview && _context is null && now < preview.Until &&
            Utilities.GetPlayerFromSlot(preview.Recipient.Slot) is { IsValid: true, Connected: PlayerConnectedState.Connected } player &&
            player.EntityHandle.Raw == preview.Recipient.ControllerHandle)
        {
            var color = preview.Territory;
            int blend = 0;
            if (preview.CaptureTarget is { } target)
            {
                var progress = TimeSpan.FromSeconds(Math.Max(0, now - preview.StartedAt - .25));
                if (progress >= InfectionTerritoryRound.CaptureDuration) color = target;
                else blend = InfectionHudRelay.Blend(target, progress);
            }
            _hud?.Pulse(now, new InfectionHudRound(),
                [new(preview.Recipient, InfectionHudRole.Observer, Territory: color, CaptureBlend: blend)]);
            return;
        }

        _hudPreview = null;
        _hud?.Pulse(now, null, []); // Poll deferred removal even after the preview or mode has ended.
    }

    private InfectionHud CreateHud() => new((message, error) =>
        Logger.LogWarning(error, "{Tag} {Hud}", CaorenCupChat.Tag, message));

    private void StopHud()
    {
        _hudRound = null;
        _hudPreview = null;
        HudOnly(() => _hud?.Stop(Server.EngineTime));
    }

    private void HudOnly(Action update)
    {
        try { update(); }
        catch (Exception ex) { ReportHudFailure(ex); }
    }

    private void ReportHudFailure(Exception ex)
    {
        if (_warnedHudRead) return;
        _warnedHudRead = true;
        Logger.LogWarning(ex, "{Tag} 生化 HUD 状态读取或更新失败", CaorenCupChat.Tag);
    }

    private void CheckProtectionInput(CCSPlayerController? player, PlayerButtons input)
    {
        if (_runtime?.TeamsLocked == true && InfectionNative.IsHuman(player))
            _territory?.AttackedOrMoved(player!.EntityHandle.Raw, input);
    }

    private HookResult OnDamage(CCSPlayerPawn victim, CTakeDamageInfo info)
    {
        var result = HookResult.Continue;
        if (CanRunGameplay && _runtime is { TeamsLocked: true } runtime && _territory is { } territory)
            Guard(() =>
            {
                result = territory.OnDamage(victim, info, runtime, Server.EngineTime);
                if (result == HookResult.Continue && info.Damage > 0 && float.IsFinite(info.Damage))
                    _events?.ObserveDamage(Server.TickCount, victim, info);
            });
        return result;
    }

    private void ClearRoundChecks() => _checkC4 = false;

    private InfectionSide LiveSide(uint player, uint pawn) =>
        _runtime is { } runtime && runtime.IsLivePawn(player, pawn, out var live) ? live.Side : InfectionSide.Observer;

    private void CloseRoundModules()
    {
        var failures = new List<Exception>();
        foreach (Action cleanup in new Action[]
        {
            () => _reload?.Suspend(), () => _events?.CloseRound(), () => _supply?.Close(), () => _equipment?.Close(), () => StopHud()
        })
        {
            try { cleanup(); }
            catch (Exception ex) { failures.Add(ex); }
        }
        if (failures.Count != 0) throw new AggregateException(failures);
    }

    private void DetachHooks()
    {
        _equipmentHooks?.Dispose();
    }

    private HookResult LoanBoundary(Action invalidate)
    {
        if (_equipment?.HasLoanTransactions == true) Guard(invalidate);
        return HookResult.Continue;
    }

    private void InvalidateLoanEvent(Func<CCSPlayerController?> user, string boundary)
    {
        // Never dereference an entity while the world fence is down. An unattributable
        // boundary cannot certify any outstanding loan as still belonging to its old life.
        uint? actor = null;
        try
        {
            if (CanRunGameplay && InfectionNative.TryRules() is not null && user() is { IsValid: true } player)
                actor = player.EntityHandle.Raw;
        }
        finally
        {
            if (actor is uint raw) _equipment?.InvalidateLoan(raw, boundary);
            else _equipment?.InvalidateAllLoans(boundary + ":unknown");
        }
    }

    private void InvalidateDisconnected(int slot, uint? player)
    {
        if (player is uint raw) _equipment?.InvalidateLoan(raw, "disconnect");
        else _equipment?.InvalidateLoanSlot(slot);
    }

    private HookResult Event(Action callback)
    {
        GuardGameplay(callback);
        return HookResult.Continue;
    }

    private void GuardGameplay(Action callback)
    {
        if (CanRunGameplay) Guard(callback);
    }

    private void Guard(Action callback)
    {
        try { callback(); }
        catch (Exception ex)
        {
            Logger.LogError(ex, "{Tag} 生化首测运行失败", CaorenCupChat.Tag);
            if (!CanRunGameplay) return;
            AbortLiveMode();
            CaorenCupChat.PrintToChatAll("生化首测遇到运行错误，回合已中止；请查看服务器日志。");
        }
    }

    private void BeforeWorldUpdate(bool simulating)
    {
        if (!simulating) { SuspendWorld("pre_world_not_simulating"); return; }
        if (!_world.ObserveWorldUpdate(simulating) || _unloading || _inStopWork) return;
        // Keep the world fence current even while idle. Only skip the native clock
        // and settlement work when no owner, event cleanup or disconnect remains.
        if (_context is null && _events is null && _deferredDisconnects.Count == 0) return;
        Guard(() =>
        {
            if (_deferStop && _context is { } stopOwner)
            {
                bool epochStop = _epochStop;
                _deferStop = false;
                var result = RequestOwnedStop(stopOwner);
                if (epochStop && result is { Success: true, Pending: false } && _context is null)
                    Logger.LogInformation("{Tag} MAPLOAN_EPOCH_STOP_CONFIRMED epoch={Epoch}", CaorenCupChat.Tag, _world.Epoch);
            }
            if (!CanRunGameplay) return;
            foreach (var id in _deferredDisconnects.ToArray())
            {
                _deferredDisconnects.Remove(id);
                CompleteDisconnect(id);
            }
            // Never use a cached true to settle loans in OnTick/OnStopped. The transaction
            // is driven only from this simulating callback, including the pending stop.
            double now = Server.EngineTime;
            if (_loanFrame is null && _context is { } owner && InfectionNative.TryRules() is not null)
            {
                _loanFrame = new(owner, _world.Epoch);
                try
                {
                    if (_pendingStop is { } pending) PulsePendingStop(pending, now);
                    else if (_runtime is { Active: true } runtime && InLoanFrame(owner))
                    {
                        _equipment?.PulseLoanSettlement();
                        if (InLoanFrame(owner) && !_inStopWork && _pendingStop is null &&
                            ReferenceEquals(_runtime, runtime) && InfectionNative.TryRules() is { WarmupPeriod: false } &&
                            runtime.Round is { } round && round.IsOpenAt(now))
                            _supply?.Pulse(round, now, runtime.Live());
                    }
                }
                finally { _loanFrame = null; }
            }
            _events?.BeforeWorldUpdate(_runtime?.Round, now, simulating: true);
        });
    }

    private void SuspendWorld(string cause)
    {
        bool wasLive = _world.Live;
        _world.Suspend();
        _reload?.Suspend();
        if (wasLive) TraceFence(cause);
    }

    private void TraceFence(string cause)
    {
        if (_context is not null)
            Logger.LogInformation("{Tag} MAPLOAN_FENCE_CLOSED epoch={Epoch} cause={Cause}", CaorenCupChat.Tag, _world.Epoch, cause);
    }

    private void EquipmentMapStarted()
    {
        _world.MapStarted();
        _reload?.ForgetMap();
        _rifleSelector.ForgetMap();
        bool outstanding = _equipment?.LoansSettled == false;
        // Do not run Stop/Close on the old objects: other subsystems also retain native raws.
        // This callback confirms a different entity epoch even on same-name changelevel.
        _equipment?.ForgetEndedMap();
        _pendingStop = null;
        _deferredDisconnects.Clear();
        ClearRoundChecks();
        _runtime = null;
        _equipment = null;
        _supply = null;
        _events = null;
        _native = null;
        _territory = null;
        _hud = CreateHud();
        _hudRound = null;
        _hudPreview = null;
        _wallPreview.ForgetMap();
        _warnedHudRead = false;
        _epochStop = _deferStop = _context is not null;
        if (_epochStop)
            Logger.LogInformation("{Tag} MAPLOAN_EPOCH_DISCARD epoch={Epoch} outstanding={Outstanding}",
                CaorenCupChat.Tag, _world.Epoch, outstanding);
    }

    private void AbortLiveMode()
    {
        if (!CanRunGameplay) return;
        HudOnly(_wallPreview.Stop);
        StopHud();
        if (!_inStopWork && _context is { } owner) RequestOwnedStop(owner);
    }

    private GameModeResult? RequestOwnedStop(GameModeRuntimeContext context)
    {
        try
        {
            // A rejected owned request can mean another mode now controls the world. Do
            // not bypass Core with a local restore that could overwrite that mode's state.
            var result = context.RequestStop is { } requestStop ? requestStop() : OnStopped(context);
            if (!result.Success) Logger.LogError("{Tag} {Failure}", CaorenCupChat.Tag, result.Message);
            return result;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "{Tag} 生化首测无法请求统一停用", CaorenCupChat.Tag);
            return null;
        }
    }
}
