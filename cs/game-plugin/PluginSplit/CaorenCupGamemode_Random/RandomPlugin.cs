using System.Reflection;
using System.Runtime.CompilerServices;
using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Gamemodes.Random;

public sealed partial class CaorenCupRandomPlugin : BasePlugin, ICaorenCupRandomApi, ICaorenCupPlayerEffectsSource
{
    public override string ModuleName => "CaorenCup Random";
    public override string ModuleVersion => "2.8.9";
    public override string ModuleAuthor => "Graslock + AI";
    private readonly RandomMatch _match = new();
    private RandomGameModeProvider _provider = null!;
    private readonly Dictionary<string, (uint Weapon, ReloadObservation Reload, float Until)> _reloads = new();
    private readonly Dictionary<uint, (int Tick, bool Generated)> _damageOrigins = new();
    private float _buyEnd;
    private string? _nativeError;
    public bool IsRunning => _match.Running;

    private readonly CancellationTokenSource _damageWarmup = new();

    // Resolve only the declared methods reached by the measured combat paths.
    // The worker must never invoke game code or read player, map or match state.
    private void PrepareDamageCallbacks()
    {
        var token = _damageWarmup.Token;
        _ = Task.Run(() => PrepareCombatPaths(token, RuntimeHelpers.PrepareMethod), token);
    }

    private static void PrepareCombatPaths(CancellationToken token, Action<RuntimeMethodHandle> compile)
    {
        void Prepare(Type owner, params string[] names)
        {
            const BindingFlags flags = BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Static |
                BindingFlags.Public | BindingFlags.NonPublic;
            foreach (var name in names)
            {
                if (token.IsCancellationRequested) return;
                try
                {
                    var method = owner.GetMethod(name, flags) ?? throw new MissingMethodException(owner.FullName, name);
                    if (method.IsAbstract || method.ContainsGenericParameters) continue;
                    compile(method.MethodHandle);
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"[草台杯] 随机乱斗预热跳过 {owner.Name}.{name}：{ex.Message}");
                }
            }
        }

        Prepare(typeof(CaorenCupRandomPlugin),
            // Original damage hooks also run before Random is selected.
            nameof(TrackDamageOrigin), nameof(PrepareCombatDamage), nameof(FinishCombatDamage),
            // Freeze end enables these branches of TickPassives for the first time.
            nameof(OnFreezeEnd), nameof(TickThirdIntel), nameof(TickReferenceBleed),
            nameof(TickReferenceSmoke), nameof(TickReferenceEntities), nameof(EnsureReferenceNeutralChickens),
            nameof(SyncSmokeVisuals), nameof(TickSecondPassive), nameof(TickReferenceGrenade),
            nameof(ObserveReferencePosition), nameof(TickReferenceSilence), nameof(Ram),
            nameof(SyncPlayerVisuals), nameof(Status),
            // Weapon fire and bullet impact.
            nameof(OnShot), nameof(OnReferenceMedicTrace), nameof(ApplyReferenceExtraTrajectories), nameof(BreakCloak),
            // Ordinary hits and the checks immediately following health loss.
            nameof(OnHurt), nameof(Record), nameof(DamageAttacker), nameof(DamageWeapon), nameof(DamageSource),
            nameof(NearbyArmy), nameof(ReferenceScavengeDamage), nameof(ReserveInsurance), nameof(RecordOpenings),
            nameof(ApplyReferenceRewind), nameof(ApplyEmergencyCard), nameof(ArmorBuddy), nameof(KineticHit),
            nameof(ApplyReferenceBleed), nameof(ApplyReferenceSwap),
            // Death, rewards and supplies.
            nameof(OnDeath), nameof(Award), nameof(QueueReferenceRespawn), nameof(KillSupplies),
            nameof(SmokeKillSupply), nameof(GrowOnKill), nameof(RescueTeam), nameof(DeathSupplies));

        Prepare(typeof(RandomMatch),
            nameof(RandomMatch.CancelActiveChoices), nameof(RandomMatch.SetDuelDomain), nameof(RandomMatch.Record),
            nameof(RandomMatch.Usage), nameof(RandomMatch.TryReserve), nameof(RandomMatch.AwardPerformance));
    }

    public override void Load(bool hotReload)
    {
        try { CaorenCupNativeEngine.Initialize(ModuleDirectory); }
        catch (Exception exception) { _nativeError = exception.Message; }
        _provider = new RandomGameModeProvider(ValidateMap, StartMatch, StopMatch);
        CaorenCupGameModeRegistry.Register(_provider);
        CaorenCupRandomAccess.Publish(this);
        CaorenCupPlayerEffectsAccess.Publish(this);
        AddCommand("css_rbdebug", "随机乱斗管理员测试", DebugCommand);
        AddCommand("css_rbskill", "发动随机乱斗主动技能", SkillCommand);
        AddCommand("css_rbcast", "发动指定键位的主动技能", CastSlotCommand);
        AddCommand("css_rbkeys", "查看随机乱斗主动技能绑键方法", SkillBindingGuide);
        RegisterEventHandler<EventRoundStart>(OnRoundStart);
        RegisterEventHandler<EventRoundFreezeEnd>(OnFreezeEnd);
        RegisterEventHandler<EventRoundEnd>(OnRoundEnd);
        RegisterEventHandler<EventWeaponReload>(OnReload);
        RegisterEventHandler<EventPlayerHurt>(OnHurt);
        RegisterEventHandler<EventPlayerDeath>(OnDeath, HookMode.Pre);
        RegisterEventHandler<EventPlayerSpawn>(OnSpawn);
        RegisterEventHandler<EventOtherDeath>(OnReferenceChickenDeath, HookMode.Pre);
        RegisterEventHandler<EventBulletImpact>(OnReferenceMedicTrace);
        RegisterReferenceSoundFilter();
        RegisterEventHandler<EventItemPurchase>(OnReferencePurchase);
        RegisterListener<Listeners.OnServerPrecacheResources>(manifest =>
        {
            manifest.AddResource(ReferenceWallModel);
            manifest.AddResource(ReferenceBlastParticle);
        });
        RegisterEventHandler<EventPlayerTeam>((e, _) =>
        {
            if (e.Userid is { } player && Actor(player))
            {
                if (e.Oldteam != e.Team && IsRunning) ClearReferenceLife(player);
                if (e.Team is not (2 or 3)) RestorePlayerSize(player);
                _match.ObservePlayer(Identity(player) with { Team = e.Team });
            }
            return HookResult.Continue;
        });
        RegisterEventHandler<EventGrenadeThrown>(OnManualThrow);
        RegisterEventHandler<EventWeaponFire>(OnShot);
        RegisterEventHandler<EventPlayerBlind>(OnReferenceBlindPre, HookMode.Pre);
        RegisterEventHandler<EventPlayerBlind>(OnBlind);
        RegisterEventHandler<EventFlashbangDetonate>(OnFlashExplosion);
        RegisterEventHandler<EventHegrenadeDetonate>(OnHeExplosion);
        RegisterEventHandler<EventDecoyStarted>(OnPearlStarted);
        PrepareDamageCallbacks();
        RegisterListener<Listeners.OnEntityTakeDamagePre>(TrackDamageOrigin);
        RegisterListener<Listeners.OnEntityCreated>(TrackProjectile);
        RegisterListener<Listeners.OnEntityDeleted>(entity =>
        {
            if (_visuals.Round != 0) _visuals.Forget(entity.EntityHandle.Raw);
        });
        RegisterListener<Listeners.OnEntityTakeDamagePost>(FinishCombatDamage);
        RegisterGrenadeCapacity();
        RegisterSecondBatchWeapons();
        RegisterListener<Listeners.CheckTransmit>(FilterInsightTransmit);
        RegisterEventHandler<EventPlayerDisconnect>((e, _) =>
        {
            if (Actor(e.Userid))
            {
                TrackIdentity(e.Userid!);
                _reloads.Remove(Id(e.Userid!));
                ClearReferenceLife(e.Userid!);
            }
            return HookResult.Continue;
        }, HookMode.Pre);
        RegisterEventHandler<EventBombPlanted>((e, _) => { _roundBombPlanted = true; Record(e.Userid, "plant"); Award(e.Userid, RandomPerformanceEvent.Plant, "plant"); return HookResult.Continue; });
        RegisterEventHandler<EventBombDefused>((e, _) => { Record(e.Userid, "defuse"); Award(e.Userid, RandomPerformanceEvent.Defuse, "defuse"); return HookResult.Continue; });
        TickDispatch.Register(this, TickReloads, TickDraftFreeze, TickPassives,
            TickBounces, TickInsight, TickBlackHoles, () => ReleaseRoots());
        RegisterListener<Listeners.OnMapStart>(_ => PrepareNeutralSites());
        RegisterListener<Listeners.OnMapEnd>(EndMap);
        if (hotReload) PrepareNeutralSites();
        CaorenCupModuleRegistry.Register(new CaorenCupModuleDescriptor(this, "random", "随机乱斗", "RandomMode",
            () => "/gamemode random 选择随机乱斗；/randombuffs 查看强化", () => $"随机乱斗2.2 | 回合{_match.Round}/24 | {(IsRunning ? "运行中" : "未启动")}",
            () => "打满24回合，每回合积攒强化券，购买并升级整场生效的BUFF。", () => null, null));
    }
    public override void Unload(bool hotReload)
    {
        _damageWarmup.Cancel();
        UnregisterGrenadeCapacity();
        UnregisterSecondBatchWeapons();
        EndMap(); CaorenCupRandomAccess.Withdraw(this); CaorenCupGameModeRegistry.Unregister(_provider);
        CaorenCupPlayerEffectsAccess.Withdraw(this);
        CaorenCupModuleRegistry.Unregister(this);
    }
    private void EndMap()
    {
        _neutralMapRevision++;
        _neutralSites = null;
        _pearlNavUnavailable = false;
        var runtime = CaorenCupCoreAccess.TryGet()?.GameModes;
        if (runtime?.State.ModeId == "random") runtime.Stop();
        StopMatch();
    }
    private void StartMatch() => _match.Start();

    private void ResetReferenceRound()
    {
        EndVisualRound();
        _referenceBleeding.Clear();
        _referenceMedicHits.Clear();
        _referenceGrenadeDue.Clear();
        _referenceInsight.Clear();
        _referencePositions.Clear();
        _referenceCloak.Clear();
        ResetReferenceSilence();
        _referenceOverdrive.Clear();
        _nextReferenceSmoke = 0;
        ClearReferenceEntities();
    }
    private void StopMatch()
    {
        ReleaseRoots(all: true);
        ResetReferenceRound();
        ClearReferenceWeapons();
        _referenceRespawnCooldown.Clear();
        ResetSecondBatchState();
        ResetThirdBatch();
        RestoreAttributes();
        _match.Stop(); _reloads.Clear(); _damageOrigins.Clear(); _buyEnd = 0;
        _draftCutRound = 0;
        _nextDraftCheck = 0;
        _insurance.Clear(); _healthBeforeDamage.Clear(); _directDamage.Clear(); _combatSeconds.Clear(); _deathInventory.Clear();
        _throws.Clear(); _shots.Clear(); _flashExplosions.Clear(); _flashChainTargets.Clear();
        _deaths.Clear(); _lastPassiveTick = 0; _deathEventSequence = 0;
        ClearGrenadeLimitReplication();
        _manualHe.Clear(); _manualSmokes.Clear();
        foreach (var item in _generatedProjectiles.Values) if (item.Handle.Value is { IsValid: true } entity) entity.Remove();
        _generatedProjectiles.Clear();
        _projectileHandles.Clear();
    }
    private static CCSGameRules? Rules() => Utilities.GetGameRules();
    private static bool Human(CCSPlayerController? p) => p is { IsValid: true, IsBot: false, IsHLTV: false } && p.SteamID != 0;
    private static bool OnlineHuman(CCSPlayerController? p) => Human(p) && p!.Connected == PlayerConnectedState.Connected;
    private static bool Actor(CCSPlayerController? p) => p is { IsValid: true, IsHLTV: false } && (p.IsBot || p.SteamID != 0);
    private static bool Participant(CCSPlayerController? p) => Actor(p) && p!.TeamNum is 2 or 3;
    private static string Id(CCSPlayerController p) => p.IsBot ? $"bot:{p.EntityHandle.Raw}" : p.SteamID.ToString();
    private static RandomPlayerIdentity Identity(CCSPlayerController p) => new(Id(p), p.PlayerName, p.TeamNum, p.IsBot);
    private void TrackIdentity(CCSPlayerController p) => _match.ObservePlayer(Identity(p));
    private bool BuyWindow(CCSPlayerController p) => Participant(p) && p.PawnIsAlive && _match.RoundOpen &&
        Rules() is { WarmupPeriod: false } rules && (rules.FreezePeriod || Server.CurrentTime <= _buyEnd);
    private GameModeResult ValidateMap()
    {
        if (!CaorenCupNativeEngine.Available) return GameModeResult.Fail(_nativeError ?? "随机乱斗原生组件未加载。");
        if (!CaorenCupPlayerEffectsAccess.ConsumerAvailable) return GameModeResult.Fail("需要加载配套版本的娱乐模块以提供个人效果。");
        if (!_grenadeAcquireHooked) return GameModeResult.Fail("投掷物容量原生接口不可用。");
        if (RandomCatalog.Find(RandomCatalog.PistolMaster) is not null && (!_pistolAcquireHooked || !_pistolUseHooked))
            return GameModeResult.Fail("随机乱斗武器限制接口不可用。");
        try
        {
            CaorenCupSmokeCoverage.EnsureAvailable();
            _ = SmokeFactory.Value;
            _ = HeFactory.Value;
            _ = MolotovFactory.Value;
        }
        catch (Exception exception) { return GameModeResult.Fail("引擎接口验证未通过。" + exception.Message); }
        var bomb = Utilities.FindAllEntitiesByDesignerName<CBombTarget>("func_bomb_target").Any();
        var t = Utilities.FindAllEntitiesByDesignerName<CBaseEntity>("info_player_terrorist").Any();
        var ct = Utilities.FindAllEntitiesByDesignerName<CBaseEntity>("info_player_counterterrorist").Any();
        if (bomb && t && ct && _neutralSites is null) PrepareNeutralSites();
        return bomb && t && ct ? GameModeResult.Ok("爆破目标和双方出生点检查通过。") : GameModeResult.Fail("随机乱斗需要爆破目标及双方有效出生点。");
    }
    private HookResult OnRoundStart(EventRoundStart e, GameEventInfo info)
    {
        if (!IsRunning) return HookResult.Continue;
        var rules = Rules();
        if (rules is null || rules.WarmupPeriod) return HookResult.Continue;
        var players = Utilities.GetPlayers().Where(Participant).ToArray();
        foreach (var p in players) TrackIdentity(p);
        if (_match.BeginRound(rules.TotalRoundsPlayed + 1, players.Select(Id)))
        {
            ResetReferenceRound();
            _visuals.Reset(CaorenCupVisualEffects.BeginRound(RandomVisualSession.Mode));
            ResetSecondBatchState();
            ResetThirdBatch();
            _reloads.Clear(); _damageOrigins.Clear(); _buyEnd = 0;
            _insurance.Clear(); _healthBeforeDamage.Clear(); _directDamage.Clear(); _combatSeconds.Clear(); _deathInventory.Clear();
            _throws.Clear(); _shots.Clear(); _flashExplosions.Clear(); _flashChainTargets.Clear();
            _deaths.Clear();
            foreach (var p in players)
            {
                SyncGrenadeLimits(p, Id(p));
                CaorenCupChat.PrintToChat(p, "本回合已获得4张强化券，输入 /randombuffs 选择强化。");
                GiveRoundSupplies(p);
            }
        }
        else if (_match.RoundOpen && _match.Round == rules.TotalRoundsPlayed + 1 &&
                 CaorenCupVisualEffects.CurrentRound(RandomVisualSession.Mode) == 0)
        {
            // GameCommencing may reset the dispatcher without advancing the scoreboard.
            // Rebind visuals only; never issue coupons or start a second gameplay round.
            EndVisualRound();
            _visuals.Reset(CaorenCupVisualEffects.BeginRound(RandomVisualSession.Mode));
        }
        return HookResult.Continue;
    }
    private HookResult OnFreezeEnd(EventRoundFreezeEnd e, GameEventInfo info)
    {
        if (IsRunning && _match.RoundOpen && _buyEnd == 0)
        {
            _match.CancelActiveChoices();
            _buyEnd = Server.CurrentTime + (ConVar<float>.Find("mp_buytime")?.Value ?? 20f);
        }
        return HookResult.Continue;
    }
    private HookResult OnRoundEnd(EventRoundEnd e, GameEventInfo info)
    {
        if (Rules() is not { WarmupPeriod: false } ||
            e.Reason == (int)CounterStrikeSharp.API.Modules.Entities.Constants.RoundEndReason.GameCommencing)
            return HookResult.Continue;
        if (_match.EndRound(_match.Round, (int)e.Winner))
        {
            PayRoundCash();
            ResetReferenceRound();
            _reloads.Clear();
            ReleaseRoots(all: true);
            ResetSecondBatchState();
            ResetThirdBatch();
            foreach (var player in Utilities.GetPlayers().Where(Participant).Where(player => player.PawnIsAlive))
                ApplyPawnAttributes(player);
        }
        return HookResult.Continue;
    }
    private void Record(CCSPlayerController? p, string kind, int amount = 1)
    { if (Participant(p)) { TrackIdentity(p!); _match.Record(Id(p!), kind, amount); } }
    public RandomAdminView? GetAdminView(CCSPlayerController administrator) => RandomAdminSnapshotAccess.Read(
        OnlineHuman(administrator), () => AdminManager.PlayerHasPermissions(administrator, "@css/root"),
        () => _match.AdminSnapshot(Utilities.GetPlayers().Where(p => Actor(p) && p.Connected == PlayerConnectedState.Connected).Select(Identity)));
    public RandomPlayerView? GetView(CCSPlayerController p)
    {
        if (!Participant(p)) return null;
        TrackIdentity(p);
        var view = _match.View(Id(p), BuyWindow(p));
        var rules = Rules();
        return view is null ? null : view with
        {
            CanExchange = view.CanExchange && (p.InGameMoneyServices?.Account ?? 0) >= view.ExchangeCost,
            CanSkip = view.CanSkip && IsDraftFreeze(rules),
            SkillKeys = RandomSkillKeyDirectory.Read(p.SteamID),
            CanSellBuffs = p.PawnIsAlive && _match.RoundOpen && IsDraftFreeze(rules)
                && view.PendingActiveCard is null,
            Skills = view.ActiveBindings.Select(binding =>
            {
                var card = binding.Card;
                var usage = _match.Usage(Id(p), card.Key);
                var (limit, _) = RandomReferenceRules.ActiveUse(card.Key, _match.Level(Id(p), card.Key));
                var cooldown = Math.Max(0, usage.NextAllowed - Server.CurrentTime);
                var available = p.PawnIsAlive && _match.RoundOpen && rules is { WarmupPeriod: false, FreezePeriod: false } &&
                    !_match.IsSealed(Id(p)) && !_blackHoles.ContainsKey(p.PlayerPawn.Raw) && usage.Pending == 0 &&
                    cooldown <= 0 && usage.Used < limit;
                return new RandomSkillView(card.Key, card.Name, available,
                    _match.IsSealed(Id(p)) ? "单挑领域中暂时失效" : usage.Pending > 0 ? "正在执行" : cooldown > 0 ? $"冷却 {cooldown:F1} 秒" :
                    usage.Used >= limit ? "本回合已用完" : available ? "可以发动" : "等待正式交战并存活");
            }).ToArray()
        };
    }
    private GameModeResult PlayerAction(CCSPlayerController p, Func<GameModeResult> action)
    {
        if (!Participant(p)) return GameModeResult.Fail("请先加入参赛队伍。");
        TrackIdentity(p);
        return action();
    }
    public GameModeResult Purchase(CCSPlayerController p, string key, long revision) => PlayerAction(p, () =>
    {
        var result = _match.Purchase(Id(p), key, revision, BuyWindow(p), IsDraftFreeze(Rules()));
        if (result.Success)
        {
            ApplyPawnAttributes(p);
            GiveRoundSupplies(p, key);
            if (RandomCatalog.Find(key)?.Active == true) AnnounceSkillBindings(p);
        }
        return result;
    });

    public GameModeResult Sell(CCSPlayerController p, string key, long revision) => PlayerAction(p, () =>
    {
        var result = _match.Sell(Id(p), key, revision, p.PawnIsAlive && IsDraftFreeze(Rules()));
        if (result.Success)
        {
            // The resurrection cooldown belongs to the whole match, even after dropping the card.
            if (key != ReferenceBuffs.Respawn) ResetReferenceUsage(p, key);
            ApplyPawnAttributes(p);
            if (RandomCatalog.Find(key)?.Active == true) AnnounceSkillBindings(p);
        }
        return result;
    });

    public GameModeResult ResolveActiveChoice(CCSPlayerController p, string discardKey, long revision) => PlayerAction(p, () =>
    {
        var candidate = _match.View(Id(p), BuyWindow(p))?.PendingActiveCard;
        var result = _match.ResolveActiveChoice(Id(p), discardKey, revision, p.PawnIsAlive && IsDraftFreeze(Rules()));
        if (result.Success && candidate is not null && candidate.Key != discardKey)
        {
            ApplyPawnAttributes(p);
            GiveRoundSupplies(p, candidate.Key);
            AnnounceSkillBindings(p);
        }
        return result;
    });

    public GameModeResult SkipDraft(CCSPlayerController p, long revision) => PlayerAction(p, () =>
        _match.SkipDraft(Id(p), revision, p.PawnIsAlive && IsDraftFreeze(Rules())));
    public GameModeResult Reroll(CCSPlayerController p, long revision) => PlayerAction(p,
        () => _match.Reroll(Id(p), revision, BuyWindow(p)));
    public GameModeResult UpgradeBase(CCSPlayerController p, RandomBaseStat stat, long revision) => PlayerAction(p, () =>
    {
        var result = _match.UpgradeBase(Id(p), stat, revision, BuyWindow(p));
        if (result.Success) ApplyPawnAttributes(p);
        return result;
    });
    public GameModeResult Exchange(CCSPlayerController p, long revision) => PlayerAction(p,
        () => _match.Exchange(Id(p), revision, BuyWindow(p), amount =>
        {
            var money = p.InGameMoneyServices; if (money is null || money.Account < amount) return false;
            SetWallet(p, money, money.Account - amount);
            return true;
        }));
    private HookResult OnReload(EventWeaponReload e, GameEventInfo info)
    {
        var p = e.Userid;
        if (!IsRunning || !_match.RoundOpen || !Participant(p) || !p!.PawnIsAlive) return HookResult.Continue;
        TrackIdentity(p);
        var weapon = p.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value;
        if (weapon is { IsValid: true } && weapon.ReserveAmmo.Length > 0)
            _reloads[Id(p)] = (weapon.EntityHandle.Raw, new(weapon.Clip1, weapon.ReserveAmmo[0]), Server.CurrentTime + 15);
        return HookResult.Continue;
    }
    private void TickReloads()
    {
        if (!IsRunning || _reloads.Count == 0) return;
        foreach (var p in Utilities.GetPlayers().Where(Participant))
        {
            var id = Id(p); if (!_reloads.TryGetValue(id, out var pending)) continue;
            var pawn = p.PlayerPawn.Value; var weapon = pawn?.WeaponServices?.ActiveWeapon.Value;
            if (!p.PawnIsAlive || pawn is null || weapon is not { IsValid: true } || weapon.EntityHandle.Raw != pending.Weapon || Server.CurrentTime > pending.Until)
            { _reloads.Remove(id); continue; }
            var reloading = weapon.As<CCSWeaponBase>().InReload;
            if (pending.Reload.Observe(weapon.Clip1, weapon.ReserveAmmo[0], reloading))
            {
                ApplyReloadRecovery(p, pawn);
                _reloads.Remove(id);
            }
            else if (pending.Reload.Finished) _reloads.Remove(id);
        }
    }
    private bool ApplyReloadRecovery(CCSPlayerController player, CCSPlayerPawn pawn)
    {
        var recovery = _match.ReloadRecovery(Id(player), true);
        return Heal(pawn, recovery.Health) + Armor(pawn, recovery.Armor) > 0;
    }

    private static bool Enemy(CCSPlayerController? attacker, CCSPlayerController victim) => attacker is { IsValid: true } &&
        attacker.Slot != victim.Slot && attacker.TeamNum is 2 or 3 && victim.TeamNum is 2 or 3 && attacker.TeamNum != victim.TeamNum;
    private HookResult TrackDamageOrigin(CEntityInstance entity, CTakeDamageInfo info)
    {
        if (PrepareCombatDamage(entity, info)) return HookResult.Handled;
        if (!IsRunning || !_match.RoundOpen || !entity.IsValid) return HookResult.Continue;
        var designer = entity.DesignerName;
        if (designer == "chicken")
        {
            // Snapshot ownership before the engine clears the chicken's handles.
            if (IsNeutralChicken(entity.As<CChicken>()))
                TrackReferenceChicken(entity);
            else
                _referenceChickenIndices.Remove((int)entity.Index);
        }
        else if (designer == "player")
        {
            _damageOrigins[entity.EntityHandle.Raw] = (Server.TickCount,
                Generated(info));
            var pawn = entity.As<CCSPlayerPawn>();
            _healthBeforeDamage[entity.EntityHandle.Raw] = (info.Handle, pawn.Health, pawn.ArmorValue);
        }
        return HookResult.Continue;
    }
    private bool GeneratedDamage(CCSPlayerPawn pawn) => _damageOrigins.TryGetValue(pawn.EntityHandle.Raw, out var origin) &&
        origin.Tick == Server.TickCount && origin.Generated;
    private HookResult OnHurt(EventPlayerHurt e, GameEventInfo info)
    {
        if (!IsRunning) return HookResult.Continue;
        Record(e.Attacker, "damage", e.DmgHealth);
        return HookResult.Continue;
    }
    private HookResult OnDeath(EventPlayerDeath e, GameEventInfo info)
    {
        if (!IsRunning) return HookResult.Continue;
        var p = e.Userid;
        if (!Participant(p)) return HookResult.Continue;
        if (!_deaths.Add((_match.Round, p!.PlayerPawn.Raw))) return HookResult.Continue;
        var deathSequence = ++_deathEventSequence;
        Record(p, "death"); Record(e.Attacker, "kill");
        _reloads.Remove(Id(p!));
        ClearReferenceLife(p);
        QueueReferenceRespawn(p);
        var enemyKill = Enemy(e.Attacker, p!);
        var direct = enemyKill && p!.PlayerPawn.Value is { } victimPawn && !GeneratedDamage(victimPawn) &&
            e.Weapon is not ("planted_c4" or "world" or "worldspawn" or "trigger_hurt");
        if (direct)
        {
            var eventId = $"death:{deathSequence}";
            Award(e.Attacker, RandomPerformanceEvent.Kill, eventId);
            Award(p, RandomPerformanceEvent.Death, eventId);
            if (e.Assister is { IsValid: true } assister && Enemy(assister, p) && assister.Slot != e.Attacker!.Slot)
                Award(assister, RandomPerformanceEvent.Assist, eventId);
            KillSupplies(e.Attacker!);
            ApplyReferenceKillHeal(e.Attacker!);
            ApplyReferenceDeathHeal(p);
            SmokeKillSupply(e.Attacker!, p);
            GrowOnKill(p, e.Attacker!);
            RescueTeam(p);
            DeathSupplies(p);
        }
        if (direct) Effect(Id(p!), RandomCatalog.Ghost, 1, 0, () => SpawnGhost(p!));
        return HookResult.Continue;
    }
}

public sealed class RandomGameModeProvider(Func<GameModeResult> validateMap, Action start, Action stop) : ICaorenCupGameModeProvider
{
    private static GameModeCvarDefinition Fixed(string name, string value, GameModeCvarType type = GameModeCvarType.Integer) =>
        new(name, type, value, WebEditable: false, GameEditable: false);
    public GameModeDescriptor Descriptor { get; } = new("random", "随机乱斗", "CaorenCupGamemode_Random", [], null, GameModeDefaults.WarmupSeconds,
    [
        Fixed("mp_maxrounds", "24"), Fixed("mp_match_can_clinch", "0", GameModeCvarType.Boolean),
        Fixed("mp_halftime", "1", GameModeCvarType.Boolean), Fixed("mp_overtime_enable", "0", GameModeCvarType.Boolean),
        Fixed("mp_winlimit", "0"), Fixed("mp_timelimit", "0"),
        .. RandomRoundCash.ModeSettings,
        // Make room in the stock buy/pickup pipeline; the CanAcquire hook applies each player's actual limits.
        Fixed("ammo_grenade_limit_total", RandomGrenadeCapacity.EngineTotal.ToString()),
        Fixed("ammo_grenade_limit_flashbang", RandomGrenadeCapacity.EnginePerType.ToString()),
        Fixed("ammo_grenade_limit_default", RandomGrenadeCapacity.EnginePerType.ToString()),
        Fixed("mp_match_end_restart", "0", GameModeCvarType.Boolean),
        Fixed("mp_freezetime", "25"),
        new("mp_roundtime_defuse", GameModeCvarType.Decimal, "1.92", "0.1", "15"),
        new("mp_round_restart_delay", GameModeCvarType.Decimal, "7", "0", "30"),
        new("mp_buytime", GameModeCvarType.Decimal, "20", "0", "99999"),
    ], ConfigFileName: "default_random.cfg");
    public GameModeResult ValidateStart(GameModeStartRequest request, GameModeRuntimeContext context) => validateMap();
    public GameModeResult OnWarmupStarted(GameModeRuntimeContext context)
    { stop(); context.ExecuteServerCommand("css_reset_plu"); return GameModeResult.Ok("随机乱斗热身开始。"); }
    public GameModeResult OnLiveStarted(GameModeRuntimeContext context)
    { start(); context.ExecuteServerCommand("mp_warmup_end"); return GameModeResult.Ok("随机乱斗开始。"); }
    public GameModeResult OnStopped(GameModeRuntimeContext context) { stop(); return GameModeResult.Ok("随机乱斗已停止。"); }
}
