using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Entities.Constants;
using System.Numerics;
using System.Diagnostics;
using CaorenCup.Contracts;

namespace CaorenCup.Gamemodes.Chaos;

public sealed class CarnivalDeck
{
    private readonly HashSet<int> used = [];
    internal void Reserve(int id) => used.Add(id);
    public int Chance { get; private set; } = 25;
    internal CarnivalDeck Copy()
    {
        var result = new CarnivalDeck { Chance = Chance };
        result.used.UnionWith(used);
        return result;
    }
    public int Pick(IEnumerable<int> eligible, Random random, Func<int, bool>? tryPlan = null)
    {
        if (Chance == 0) { Chance = 25; return 0; }
        var options = eligible.Except(used).ToArray();
        if (options.Length == 0) return 0;
        // Select uniformly among playable cards without solving all sixteen combinations.
        int id = 0;
        if (tryPlan != null)
        {
            random.Shuffle(options);
            id = Array.Find(options, candidate => tryPlan(candidate));
            if (id == 0) return 0;
        }
        if (random.Next(100) >= Chance) { Chance += 25; return 0; }
        Chance = 0;
        if (tryPlan == null) id = options[random.Next(options.Length)];
        used.Add(id);
        return id;
    }
}

public sealed partial class ChaosPlugin
{
    private static readonly string[] RecallProjectiles =
    [
        "hegrenade_projectile", "flashbang_projectile", "smokegrenade_projectile",
        "decoy_projectile", "molotov_projectile"
    ];

    internal static void ClearRecallEffects(Func<string, bool> any, Action<string> removeGroup)
    {
        // CSS searches by substring. A miss rules out all five projectile classes.
        // Removal can spawn new effects, so keep separate snapshots and fire last.
        if (any("_projectile"))
            foreach (var name in RecallProjectiles) removeGroup(name);
        removeGroup("inferno");
    }

    private Festival? _festival;
    private IceSpawns.MapData _mapData = IceSpawns.MapData.Empty;
    private int _mapGeneration;
    private void PrepareMap()
    {
        int generation = ++_mapGeneration;
        Server.NextWorldUpdate(() =>
        {
            if (generation != _mapGeneration || _prepareStop.IsCancellationRequested) return;
            _mapData = IceSpawns.ReadMap();
            Console.WriteLine($"[草台杯] 轮盘地图准备：{_mapData.Spawns.Length} 个候选点，{_mapData.Navigation.Length} 个导航面。");
        });
    }
    private static readonly string[] Names = ["", "跳狙飞人", "战争前线", "红绿灯", "速度游戏", "注意脚底", "瞎子战争", "冰封标本", "泥头车", "卡了卡了！", "快慢刀", "瞪眼法", "下劈！", "别踩我的脚印", "诱饵门票", "临时施工", "租来的隐身"];
    private static readonly string[] Guides = [
        "",
        "仅鸟狙和刀，低重力高跳，空中也能精准射击。",
        "150 生命、满甲，开局领取 20 枚投掷物。手雷冲击会推开敌我双方。",
        "黄灯 2 秒预备，红灯停步停火，可安拆包。违规扣血，绿灯解冻。",
        "全场 1.75 倍速，无限备弹，仍需换弹。爆破 210 游戏秒。",
        "小人只有刀，50 生命，持刀跑得快。下一回合双方互换体型。",
        "双方间歇同步失去视野。黑屏中仍能行动、战斗和安拆包。",
        "致命伤改为冰封，射中队友可解救。全冻即败，超时比较未冻结人数。",
        "持续移动可加速到 750。速度达到 350 后撞击或急停产生冲击。",
        "每 4～8 秒回溯到 0.2～1.2 秒前的安全地面，血量、准星和弹药不回滚。",
        "每 5～10 秒随机更换全场速度。无限备弹，仍需换弹。",
        "持刀注视敌人身体 0.4 秒，头部进度 ×4。连按 6 次跳跃挣脱并回出生点。",
        "下落中左键跟随准星斜劈，右键垂直重劈。命中反弹，落地前不能互劈。",
        "跑动留下脚印，敌人踩中弹起，自己和队友可按跳跃借力。",
        "诱饵生效后按第一技能键或 /ticket 传送，门票有效 8 秒。",
        "技能键 1 预览、确认或拆除，2 切换，3 取消。备用指令 /build 1、2、3。",
        "静步移动 2 秒后敌人看不见你和武器，保持静步跳落无声、不现形。狂欢免费。爆破需至少 500，每秒收费 500，最多 8 秒。"
    ];
    private static readonly int[] Seconds = [0, 90, 60, 45, 30, 30, 30, 120, 45, 60, 90, 30, 90, 30, 45, 45, 30];

    private void RegisterCarnival()
    {
        AddCommand("css_chaosfx", "狂欢装饰：0 无，1 少，2 多，3 极多", (p, cmd) =>
        {
            if (p == null) return;
            int level = int.TryParse(cmd.GetArg(1), out var requested) ? requested : -1;
            int result = Decoration(p.SteamID, level);
            ChaosChat.Reply(p, result < 0 ? "装饰设置保存失败" : $"狂欢装饰档位 {result}，使用 /chaosfx 0～3 切换。");
        });
        RegisterSkills();
        RegisterHudFallback();
        RegisterListener<Listeners.OnMapStart>(_ => PrepareMap());
        RegisterListener<Listeners.OnMapEnd>(() => { _mapGeneration++; _mapData = IceSpawns.MapData.Empty; });
        RegisterCloakSounds();
        RegisterListener<Listeners.CheckTransmit>(list =>
        {
            if (_festival?.Id is not (7 or 11 or 13 or 14 or 15 or 16)) return;
            foreach (var (info, observer) in list)
                if (observer is { IsValid: true }) _festival.Filter(info, observer);
        });
        RegisterListener<Listeners.OnPlayerButtonsChanged>((p, pressed, _) => _festival?.Pressed(p, pressed));
        RegisterEventHandler<EventWeaponFire>((e, _) =>
        {
            if (e.Userid is { } p) _festival?.Pressed(p, PlayerButtons.Attack);
            return HookResult.Continue;
        }, HookMode.Pre);
        RegisterListener<Listeners.OnPlayerTakeDamagePre>((pawn, info) =>
        {
            if (_festival is not { } festival || festival.Id == 7) return HookResult.Continue;
            festival.Damage(pawn, info);
            return HookResult.Continue;
        });
        RegisterListener<Listeners.OnEntityTakeDamagePre>((entity, info) =>
        {
            // Match the spawned part by its full handle. The engine may
            // normalize prop_dynamic_override to a different designer name.
            if (_festival is { Id: 15 } construction && entity.IsValid &&
                construction.DamageBoard(entity.EntityHandle.Raw, info.Attacker.Raw, info.Damage))
            {
                info.Damage = 0;
                return HookResult.Handled;
            }
            if (!_live || entity.DesignerName != "player") return HookResult.Continue;
            if (_festival is { Id: 7 } ice)
            {
                ice.Damage(entity.As<CCSPlayerPawn>(), info);
                if (info.Damage <= 0) return HookResult.Handled;
            }
            if (_context is { Playing: true } && !Settled)
            {
                foreach (var module in _modules)
                {
                    module.Damage(entity.As<CCSPlayerPawn>(), info);
                    if (info.Damage <= 0) return HookResult.Handled;
                }
            }
            if (CanCredit && info.Damage > 0)
                _hits[(entity.EntityHandle.Raw, info.Handle)] = new(_journal.Current, RoundEventKind.Damage, ++_eventSequence);
            return HookResult.Continue;
        });
        RegisterListener<Listeners.OnEntityTakeDamagePost>((entity, info, result) =>
        {
            if (_context is { Playing: true } && !Settled && entity.IsValid && entity.DesignerName == "player")
                foreach (var module in _modules) module.Damaged(entity.As<CCSPlayerPawn>(), info, result);
            if (_context is { Playing: true } active && !Settled && _festival?.Recalling != true &&
                entity.IsValid && entity.DesignerName == "player" &&
                result is { Handle: not 0, WasDamageSuppressed: false, HealthLost: > 0, HealthBefore: > 0 } &&
                entity.As<CCSPlayerPawn>().Controller.Value?.As<CCSPlayerController>() is { IsValid: true } hurt)
                active.Evidence.Environment(hurt, Math.Min(result.HealthBefore, result.HealthLost),
                    info.BitsDamageType, info.Inflictor.Value?.DesignerName, active.Origin);
            if (_hits.Count > 0 && entity.IsValid &&
                _hits.Remove((entity.EntityHandle.Raw, info.Handle), out var hit) && CanCredit &&
                result is { Handle: not 0, WasDamageSuppressed: false, HealthLost: > 0, HealthBefore: > 0 } &&
                info.Attacker.Value is { IsValid: true, DesignerName: "player" } source &&
                source.As<CCSPlayerPawn>().Controller.Value?.As<CCSPlayerController>() is { IsValid: true } attacker &&
                entity.As<CCSPlayerPawn>().Controller.Value?.As<CCSPlayerController>() is { IsValid: true } victim &&
                attacker.TeamNum is 2 or 3 && victim.TeamNum is 2 or 3 && attacker.TeamNum != victim.TeamNum)
            {
                int lost = Math.Min(result.HealthBefore, result.HealthLost);
                if (_journal.TryRecord(hit, new(ParticipantId(attacker), lost, ParticipantId(victim))))
                {
                    _context?.Honor.Hit(attacker, entity.EntityHandle.Raw, lost);
                    if (RoundHonor.Eligible(victim) && _context?.Evidence.Row(attacker) is { } dealer)
                    {
                        dealer.Damage += lost;
                        if (Game == 18 && (int)info.HitGroupId is 6 or 7) dealer.Add("legHits");
                    }
                }
            }
            if (_festival is { Id: 7 } ice && entity.IsValid && entity.DesignerName == "player")
                ice.FinishIceHit(entity.As<CCSPlayerPawn>(), info, result);
        });
        RegisterEventHandler<EventGrenadeThrown>((e, _) =>
        {
            if (e.Userid is { } p) _festival?.Spent(p, e.Weapon);
            return HookResult.Continue;
        });
        RegisterEventHandler<EventHegrenadeDetonate>((e, _) =>
        {
            if (_festival?.Id == 2) _festival.Blast(new(e.X, e.Y, e.Z + 4), 500);
            return HookResult.Continue;
        });
        RegisterEventHandler<EventPlayerDeath>((e, _) =>
        {
            if (e.Userid is not { IsValid: true } p) return HookResult.Continue;
            if (!_live || !_dead.Add(p.EntityHandle.Raw)) return HookResult.Continue;
            _battleHud.Inspect(p, false);
            bool score = CanCredit;
            Relay(e);
            if (_context is { Playing: true } running && _festival?.Recalling != true && (score || running.Carnival))
                running.Evidence.Kill(p, e, running.Scripted || _festival?.SpecialHit == true, _festival?.Dark == true,
                    !running.Scripted && _festival?.DirectRam(e.Attacker, p) == true);
            if (score && _context is { } round)
            {
                round.Honor.Death(p, e.Attacker, e.Assister);
                if (e.Attacker is { IsValid: true, TeamNum: 2 or 3 } killer &&
                    p.TeamNum is 2 or 3 && killer.TeamNum != p.TeamNum)
                {
                    _journal.TryRecord(new(_journal.Current, RoundEventKind.Kill, ++_eventSequence),
                        new(ParticipantId(killer), 1, ParticipantId(p)));
                    round.Evidence.OriginKill(killer, p, round.Origin);
                    if (Game == 32 && round.Rebound(p.PlayerPawn.Raw))
                        round.Bonus(killer, 20, "反弹剑气击杀");
                }
                round.Honor.ObserveClutch(Utilities.GetPlayers().Where(other =>
                    other.IsValid && other.Slot != p.Slot && other.TeamNum is 2 or 3).ToArray());
            }
            _festival?.Death(p, e.Attacker);
            return HookResult.Continue;
        }, HookMode.Pre);
        RegisterEventHandler<EventPlayerBlind>((e, _) =>
        {
            if (_festival?.Id == 2 && e.Userid?.PlayerPawn.Value is { } pawn)
            {
                e.BlindDuration *= .35f;
                pawn.FlashDuration *= .35f;
            }
            return HookResult.Continue;
        }, HookMode.Pre);
    }
    private void EndFestival()
    {
        var old = _festival;
        _festival = null;
        _inventory.FestivalBan = null;
        try { old?.RetireOutfits(_retired); }
        finally { old?.Dispose(); }
    }
    private static Action<CCSPlayerController?>? LifeService()
    {
        var owner = CaorenCup.Contracts.CaorenCupModuleRegistry.Snapshot().FirstOrDefault(m => m.Key == "DoubleJumpFeature")?.Owner;
        return (owner as IServiceProvider)?.GetService(typeof(Action<CCSPlayerController>)) as Action<CCSPlayerController?>;
    }
    internal static bool Compatible(int id, string rule, bool lifeReset) => rule switch
    {
        "T06" => true,
        "M07" => id is not (1 or 2 or 5 or 8 or 9 or 10 or 12 or 13),
        "T09" => id is not (6 or 16),
        "W08" or "G08" or "W09" => id is not (1 or 5 or 12),
        "W10" => id is not (1 or 2 or 5 or 12 or 14),
        "G07" => id is not (1 or 2 or 5 or 12 or 14),
        "E01" => id is not (2 or 5 or 7 or 9 or 10 or 12),
        "H07" => !Festival.Timed(id),
        "H06" or "H15" => lifeReset && id != 7,
        "H05" or "H14" => lifeReset && id is not (5 or 7 or 11),
        "E05" or "E06" or "E07" or "E08" => lifeReset && id is not (1 or 5 or 7 or 12),
        _ => false
    };
    internal static IReadOnlyList<ChaosRule>? PlanExtras(
        ChaosPool pool, int id, bool exclusive, int budget, ChaosCountRange? count,
        IReadOnlySet<string> previous, IReadOnlySet<string> tags, bool lifeReset,
        Func<ChaosRule, bool> available, Random random, bool swapping = false)
    {
        if (exclusive) return [];
        const int cost = 6;
        if (budget < cost) return null;
        if (budget == cost) return count is { Minimum: > 1 } ? null : [];
        if (count is { Maximum: <= 1 }) return null;

        ChaosCountRange? remaining = count is { } range
            ? new(Math.Max(1, range.Minimum - 1), range.Maximum - 1) : null;
        // Only F05 needs another disjoint set of extras. The following ordinary group
        // uses the full pool rather than the subset compatible with this festival.
        return pool.Draw(budget - cost, previous,
            rule => !rule.Conflicts.Contains($"F{id:00}") && Compatible(id, rule.Id, lifeReset) && available(rule),
            random, tags, countRange: remaining, ensureDisjointNext: id == 5 && !swapping);
    }

    private void StartFestival(int id, bool swap, bool repeated, IReadOnlySet<string> modifiers, ChaosContext context)
    {
        if (id == 5 && !repeated)
            Assign(Utilities.GetPlayers().Where(p => p.IsValid && !p.IsHLTV && p.TeamNum is 2 or 3).ToArray(), swap);
        _festival = new Festival(id, _roles, _inventory, LifeService(), _mapData)
        {
            ShotKit = modifiers.Contains("E05") || modifiers.Contains("E07"),
            Credits = context
        };
        if (id is 1 or 5 or 12)
            _inventory.FestivalBan = (p, def) => _festival is { } f && (id != 5 || f.Tiny(p)) &&
                (def is >= 43 and <= 48 || RoundInventory.IsFirearm(def) && !(id == 1 && def == 40));
        _festival.Prepare();
    }

    private sealed partial class Festival(int id, Dictionary<ulong, bool> roles, RoundInventory inventory, Action<CCSPlayerController?>? resetLife, IceSpawns.MapData mapData) : IDisposable
    {
        public required ChaosContext Credits { get; init; }
        public int Id => id;
        public bool Settled => finished;
        public bool SpecialHit => scripted;
        public bool Dark => id == 6 && black;
        public bool Recalling => recall;
        public bool ShotKit;
        public bool Scoring => timer.IsRunning && !finished && !recall && (Timed(id) || live);
        private bool buying;
        private int revealTick = -1;
        public void Revealed() => revealTick = Server.TickCount;
        private Action? endIceShopping;
        private readonly HashSet<uint> placed = [];
        private void ScatterNewPlayers(CCSPlayerController[] roster)
        {
            if (id != 7 || !roster.Any(p => p.PawnIsAlive && !placed.Contains(p.PlayerPawn.Raw))) return;
            using var sample = new FrameSample("scatter");
            IceSpawns.Scatter(mapData.Spawns, roster, placed);
        }
        public void OpenBuy(bool alreadyRevealed)
        {
            buying = true;
            if (alreadyRevealed) Revealed();
        }

        private void ShoppingTick()
        {
            // Leave the roster at ordinary spawns until the reveal stops.
            if (revealTick < 0 || Server.TickCount <= revealTick) return;
            if (id == 1 && carriedFirearms.Count != 0) ClearDroppedReplacements();
            if (id is 1 or 5 or 12)
            {
                foreach (var player in Players())
                    if (player.PawnIsAlive && (id != 5 || Tiny(player)) && supplied.Add(player.PlayerPawn.Raw))
                        RestrictedKit(player);
            }
            if (id == 7)
            {
                if (endIceShopping == null && Proxy().GameRules!.FreezePeriod)
                {
                    endIceShopping = NumericCvar.Set("mp_buy_anywhere", 1);
                    ScatterNewPlayers(Players());
                }
                else if (Server.TickCount % 8 == 0) ScatterNewPlayers(Players());
            }
            Buy();
        }
        public static bool Timed(int i) => i is 1 or 7 or 9 or 10 or 12;
        private readonly PhaseClock clock = new(Seconds[id]);
        private readonly Stopwatch timer = new();
        private double nextPauseCheck;
        private bool paused;

        private static bool PauseRequested()
        {
            // Resolve the live rules by CSS's validated handle, not a map scan on each poll.
            var rules = Utilities.GetGameRules() ?? Proxy().GameRules!;
            return rules.MatchWaitingForResume || rules.TechnicalTimeOut || rules.GamePaused || rules.TerroristTimeOutActive || rules.CTTimeOutActive;
        }
        private readonly Stack<Action> undo = new();
        private readonly Stack<Action> temporary = new();
        private void DisableDrops()
        {
            foreach (var name in new[] { "mp_death_drop_grenade", "mp_death_drop_gun", "mp_death_drop_taser", "mp_death_drop_defuser", "mp_death_drop_healthshot" })
                if (NumericCvar.Available(name, 0)) temporary.Push(NumericCvar.Set(name, 0));
        }
        private void RestoreDrops()
        {
            while (temporary.TryPeek(out var restore))
            {
                restore();
                temporary.Pop();
            }
        }
        private readonly Dictionary<uint, Life> lives = [];
        private readonly int[] kills = new int[4];
        private bool recall, live, finished, issued;
        private double settlementDeadline;
        private int winningSide;
        private bool eliminationStarted;
        private int team = 2;
        private int nextRestock;
        private double Now => timer.Elapsed.TotalSeconds;
        private static CCSGameRulesProxy Proxy() => Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules").First();
        private static CCSPlayerController[] Players() => Utilities.GetPlayers().Where(p => p.IsValid && p.TeamNum is 2 or 3).ToArray();
        private static Vector3 Position(CCSPlayerController p)
        {
            var v = p.PlayerPawn.Value!.AbsOrigin!;
            return new(v.X, v.Y, v.Z);
        }
        private sealed class Life(Vector3 home)
        {
            public Vector3 Home = home, Origin = home;
            public double Due = double.PositiveInfinity, Protect;
            public Arc? Flight;
            public string[] Items = [];
            public int Hp, Armor, Money, Score, Deaths, Kills, Assists, Damage, Heads;
            public IReadOnlyDictionary<string, int> Grenades = new Dictionary<string, int>();
            public double RespawnRequested;
            public bool Waiting, Restocked;
            public Action<CCSPlayerPawn>? RestoreLoans;
            public Action<CCSPlayerController>? RestoreExtended;
            public bool Helmet, Defuser, Pending;
        }
        private void Set(string key, decimal value) => undo.Push(NumericCvar.Set(key, value));
        public void Prepare()
        {
            if (id == 1) TrackScoutReplacements();
            Set("mp_give_player_c4", 0);
            Set("mp_ignore_round_win_conditions", 1);
            if (id is 1 or 2 or 9 or 10 or 12 or 13 or 8) Set("sv_falldamage_scale", 0);
            if (id is 1 or 12)
            {
                Set("sv_gravity", id == 1 ? 400 : 600);
                Set("sv_jump_impulse", 500);
                Set("sv_airaccelerate", 9999);
                Set("mp_buytime", 0);
            }
            if (id == 1) { Set("weapon_accuracy_nospread", 1); Set("sv_infinite_ammo", 1); }
            if (id == 12) Set("sv_autobunnyhopping", 1);
            if (id is 4 or 9 or 10) Set("sv_infinite_ammo", 2);
            if (id == 7) { Set("mp_friendlyfire", 1); Set("mp_solid_teammates", 0); }
            if (id is 2 or 8 or 12) Set("mp_friendlyfire", 0);
            if (id is 2 or 5 or 13) Set("sv_gravity", 800);
            if (id == 5) Set("sv_jump_impulse", 301.99m);
            if (id == 4) Set("mp_c4timer", 60);
            if (id is 2 or 14)
            {
                Set("ammo_grenade_limit_total", id == 2 ? 32 : 7);
                Set("ammo_grenade_limit_default", id == 2 ? 8 : 3);
                if (id == 2) Set("ammo_grenade_limit_flashbang", 16);
            }
        }
        private static void Clock(int seconds)
        {
            var proxy = Proxy();
            proxy.GameRules!.RoundTime = seconds;
            proxy.GameRules.RoundStartTime = Server.CurrentTime;
            Utilities.SetStateChanged(proxy, "CCSGameRulesProxy", "m_pGameRules");
        }
        public void Start()
        {
            if (timer.IsRunning) return;
            buying = false;
            DisableDrops();
            if (id == 4) Set("host_timescale", 1.75m);
            Clock(Timed(id) ? clock.Seconds : clock.InitialSeconds(id == 4 ? 1.75 : 1));
            var roster = Players();
            ScatterNewPlayers(roster);

            foreach (var p in roster.Where(p => p.PawnIsAlive)) Capture(p);
            if (!Timed(id)) ChaosChat.Global($"狂欢开始！前 {clock.Seconds} 秒无限复活，随后全员归位，本回合继续爆破。");

            if (id == 9) ChaosChat.Global("服务器运行正常，接下来发生的一切都是故意的。");
            timer.Start();
        }
        private Life Capture(CCSPlayerController p)
        {
            var pawn = p.PlayerPawn.Value!;
            var stats = p.ActionTrackingServices!.MatchStats;
            if (id is 2 or 7 or 9 or 10 or 12 || Tiny(p)) RememberArmor(p);
            if (id is 2 or 14) Supply(p);
            var state = new Life(Position(p))
            {
                RestoreLoans = inventory.CaptureLoans(pawn),
                RestoreExtended = Timed(id) || live ? null : SaveStatistics(p),
                Hp = pawn.Health,
                Armor = pawn.ArmorValue,
                Helmet = pawn.ItemServices!.As<CCSPlayer_ItemServices>().HasHelmet,
                Defuser = pawn.ItemServices.As<CCSPlayer_ItemServices>().HasDefuser,
                Grenades = CaorenCup.Contracts.CaorenCupGrenadeSupply.Inventory(pawn),
                Damage = stats.Damage,
                Heads = stats.HeadShotKills,
                Money = p.InGameMoneyServices!.Account,
                Score = p.Score,
                Deaths = stats.Deaths,
                Kills = stats.Kills,
                Assists = stats.Assists,
                Items = pawn.WeaponServices!.MyWeapons.Select(w => w.Value).OfType<CBasePlayerWeapon>().Where(w => w.IsValid && w.DesignerName != "weapon_c4").Select(KitName).ToArray()
            };
            lives[p.EntityHandle.Raw] = state;
            if (id is 1 or 12) Equip(p, state);
            if (id == 5) Size(p);
            if (id is 2 or 7 or 9 or 10)
            {
                state.Hp = id == 2 ? 150 : 100;
                state.Armor = 100;
                state.Helmet = true;
                Health(pawn, state.Hp);
                pawn.ArmorValue = 100;
                pawn.ItemServices!.As<CCSPlayer_ItemServices>().HasHelmet = true;
                if (id == 7) { state.Protect = Now + 5; pawn.TakesDamage = false; }
            }
            return state;
        }
        private static string KitName(CBasePlayerWeapon weapon)
        {
            // Some loadout variants share their underlying designer entity.
            return weapon.As<CEconEntity>().AttributeManager.Item.ItemDefinitionIndex switch
            {
                23 => "weapon_mp5sd",
                60 => "weapon_m4a1_silencer",
                61 => "weapon_usp_silencer",
                63 => "weapon_cz75a",
                64 => "weapon_revolver",
                _ => weapon.DesignerName
            };
        }
        private void Equip(CCSPlayerController p, Life state)
        {
            var pawn = p.PlayerPawn.Value!;
            if (id is 1 or 12) RestrictedKit(p);
            else if (!Tiny(p)) ReconcileKit(p, state);
            Health(pawn, state.Hp);
            pawn.ArmorValue = id == 12 ? 0 : id is 9 or 10 ? 100 : state.Armor;
            pawn.ItemServices!.As<CCSPlayer_ItemServices>().HasHelmet = id is 9 or 10 || (id != 12 && state.Helmet);
            pawn.ItemServices.As<CCSPlayer_ItemServices>().HasDefuser = p.TeamNum == 3 && state.Defuser;
            Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_ArmorValue");
            Utilities.SetStateChanged(pawn, "CBasePlayerPawn", "m_pItemServices");
            if (id == 5) Size(p);
            state.RestoreLoans?.Invoke(pawn);
            resetLife?.Invoke(p);
        }
        public void Death(CCSPlayerController p, CCSPlayerController? attacker)
        {
            if (!timer.IsRunning || finished || !lives.TryGetValue(p.EntityHandle.Raw, out var state)) return;
            feedback.Remove(p.EntityHandle.Raw);
            signals.Remove(p.EntityHandle.Raw);
            if (id == 14) ClearTicket(State(p));
            if (id == 15) ClearPreview(State(p));
            if (id == 7)
            {
                // Administrative kills can bypass damage hooks. Never turn these into
                // free lives with carnival protection, or count a corpse as a survivor.
                RemoveIce(p.EntityHandle.Raw);
                State(p).Frozen = true;
                Console.WriteLine($"[草台杯] 冰封标本：槽位 {p.Slot} 收到原生死亡，按出局计，不走狂欢复活。");
                return;
            }
            if (live)
            {
                if (id == 16) Reveal(p, State(p));
                motion.Remove(p.EntityHandle.Raw);
                return;
            }
            if (state.Waiting) return;
            if (attacker?.TeamNum is 2 or 3 && attacker.TeamNum != p.TeamNum) kills[attacker.TeamNum]++;
            if (id == 16) Reveal(p, State(p));
            state.Origin = Position(p);
            motion.Remove(p.EntityHandle.Raw);
            state.Waiting = true;
            state.Due = Now + 2;
        }
        private static void RestoreScore(CCSPlayerController p, Life s)
        {
            if (p.InGameMoneyServices is { } wallet && wallet.Account != s.Money)
            {
                wallet.Account = s.Money;
                Utilities.SetStateChanged(p, "CCSPlayerController", "m_pInGameMoneyServices");
            }
            if (p.Score != s.Score) p.Score = s.Score;
            if (p.ActionTrackingServices?.MatchStats is not { } stats) return;
            if (stats.Damage == s.Damage && stats.HeadShotKills == s.Heads && stats.Deaths == s.Deaths &&
                stats.Kills == s.Kills && stats.Assists == s.Assists) return;
            stats.Damage = s.Damage;
            stats.HeadShotKills = s.Heads;
            stats.Deaths = s.Deaths;
            stats.Kills = s.Kills;
            stats.Assists = s.Assists;
            Utilities.SetStateChanged(p, "CCSPlayerController", "m_pActionTrackingServices");
        }
        private static void Lock(CCSPlayerPawn pawn, bool frozen)
        {
            var movement = frozen ? MoveType_t.MOVETYPE_NONE : MoveType_t.MOVETYPE_WALK;
            pawn.TakesDamage = !frozen;
            if (pawn.MoveType == movement && pawn.ActualMoveType == movement) return;
            pawn.MoveType = pawn.ActualMoveType = movement;
            Utilities.SetStateChanged(pawn, "CBaseEntity", "m_MoveType");
        }
        // Force the result through CS2's elimination path. Editing the displayed
        // team score is insufficient: the next bomb round rewrites it from native state.
        private void CompleteElimination(CCSPlayerController[] roster)
        {
            if (winningSide == 0 || Proxy().GameRules!.RoundWinStatus != 0) return;
            if (Now >= settlementDeadline)
            {
                // The roster may have disconnected during settlement. Never award
                // two wins or hold the server indefinitely waiting for a missing team.
                var fallback = winningSide == 2 ? RoundEndReason.TerroristsWin : RoundEndReason.CTsWin;
                winningSide = 0;
                Proxy().GameRules!.TerminateRound(5, fallback);
                return;
            }
            if (eliminationStarted) return;
            if (!roster.Any(p => p.TeamNum == winningSide && p.PawnIsAlive)) return;
            int losingSide = 5 - winningSide;
            eliminationStarted = true;
            Set("mp_ignore_round_win_conditions", 0);
            foreach (var loser in roster.Where(p => p.TeamNum == losingSide && p.PawnIsAlive))
            {
                if (id == 7) RemoveIce(loser.EntityHandle.Raw);
                Lock(loser.PlayerPawn.Value!, false);
                loser.CommitSuicide(false, true);
            }
        }

        private void Settle(CCSPlayerController[] roster)
        {
            finished = true;
            if (id == 7 && roster.MaxBy(p => State(p).Rescues) is { } best && State(best).Rescues > 0)
                ChaosChat.Global($"救援最多：{best.PlayerName}，共 {State(best).Rescues} 次。");
            Credits.Evidence.Objective = $"T {kills[2]} : {kills[3]} CT" + (id == 7 ? " · 未冻结人数" : " · 击杀");
            winningSide = CarnivalRules.Winner(kills[2], kills[3]);
            if (winningSide == 0)
            {
                Proxy().GameRules!.TerminateRound(5, RoundEndReason.RoundDraw);
                return;
            }
            // Keep the bomb timer from declaring a CT timeout while the winning
            // team's last player is still in the two-second respawn queue.
            Proxy().GameRules!.RoundTime += 5;
            settlementDeadline = Now + 1.5;
            if (!roster.Any(p => p.TeamNum == winningSide && p.PawnIsAlive))
                roster.FirstOrDefault(p => p.TeamNum == winningSide)?.Respawn();
            CompleteElimination(roster);
        }

        public void Tick()
        {
            if (finished)
            {
                if (winningSide != 0) CompleteElimination(Players());
                return;
            }
            if (!buying && !timer.IsRunning) return;
            ExpireLines(Now);
            if (timer.IsRunning || paused)
            {
                if (paused || Now >= nextPauseCheck)
                {
                    nextPauseCheck = Now + .1;
                    if (PauseRequested()) { timer.Stop(); paused = true; return; }
                    paused = false;
                    timer.Start();
                }
            }
            if (id == 1) CheckScouts();
            if (id == 16) PrepareOutfits();
            if (!timer.IsRunning)
            {
                if (buying) ShoppingTick();
                return;
            }
            var players = Players();
            double now = Now;
            if (id == 10)
            {
                // Keep the native clock on the same real-time deadline as the score, even in a slow gear.
                var proxy = Proxy();
                var rules = proxy.GameRules!;
                float start = Server.CurrentTime - (float)now;
                if (Math.Abs(rules.RoundStartTime - start) > .06f)
                {
                    rules.RoundStartTime = start;
                    Utilities.SetStateChanged(proxy, "CCSGameRulesProxy", "m_pGameRules");
                }
            }
            if (id == 7)
            {
                ScatterNewPlayers(players);
                kills[2] = players.Count(p => p.TeamNum == 2 && p.PawnIsAlive && !State(p).Frozen);
                kills[3] = players.Count(p => p.TeamNum == 3 && p.PawnIsAlive && !State(p).Frozen);
            }
            if (Timed(id) && (now >= clock.Seconds || (id == 7 && (kills[2] == 0 || kills[3] == 0))))
            {
                Settle(players);
                return;
            }
            if (!Timed(id) && !live && !recall && clock.At(now) != Stage.Carnival)
            {
                recall = true;
                Credits.Projectiles.Clear();
                resetLife?.Invoke(null);
                if (id == 16) foreach (var p in players) Reveal(p, State(p));
                ReleaseRedLocks();
                if (black) Fade(false);
                feedback.Clear(); signals.Clear(); nextClock = 0;
                black = false; light = 0; nextChange = 0; ClearBoards(); ExpireLines(double.PositiveInfinity); motion.Clear(); prints.Clear();
                ChaosChat.Global("狂欢结束，全员归位！无限复活已关闭，爆破任务开始。");
                ClearRecallEffects(
                    static part => Utilities.FindAllEntitiesByDesignerName<CBaseEntity>(part).Any(),
                    static name =>
                    {
                        foreach (var entity in Utilities.FindAllEntitiesByDesignerName<CBaseEntity>(name).ToArray())
                            entity.Remove();
                    });
            }
            if (live)
            {
                foreach (var p in players.Where(p => p.PawnIsAlive && !lives.ContainsKey(p.EntityHandle.Raw))) Capture(p);
                Mechanics(players, now);
                return;
            }
            if (!Timed(id) && Server.TickCount % 8 == 0)
                foreach (var player in players)
                    if (lives.TryGetValue(player.EntityHandle.Raw, out var baseline)) RestoreScore(player, baseline);
            List<CCSPlayerController> due = id == 7 ? [] : players.Where(p => !p.PawnIsAlive && lives.TryGetValue(p.EntityHandle.Raw, out var s) && (recall || now >= s.Due) && (!s.Pending || now - s.RespawnRequested > .5)).ToList();
            for (int i = 0; i < 4 && due.Count > 0; i++)
            {
                var p = due.FirstOrDefault(p => p.TeamNum == team) ?? due[0];
                team = 5 - p.TeamNum;
                due.Remove(p);
                motion.Remove(p.EntityHandle.Raw);
                lives[p.EntityHandle.Raw].Pending = true;
                lives[p.EntityHandle.Raw].RespawnRequested = now;
                p.Respawn();
                lives[p.EntityHandle.Raw].Due = double.PositiveInfinity;
                lives[p.EntityHandle.Raw].Protect = now + 3;
            }
            foreach (var p in players)
            {
                if (!p.PawnIsAlive) continue;
                var pawn = p.PlayerPawn.Value!;
                if (!lives.TryGetValue(p.EntityHandle.Raw, out var s)) s = Capture(p);
                if (s.Pending && !recall)
                {
                    if (p.InGameMoneyServices is { } wallet && wallet.Account != s.Money)
                    {
                        wallet.Account = s.Money;
                        Utilities.SetStateChanged(p, "CCSPlayerController", "m_pInGameMoneyServices");
                    }
                    Equip(p, s);
                    s.Pending = false;
                    s.Waiting = false;
                }
                if (!recall)
                {
                    if (s.Protect > 0 && !State(p).Controlled)
                    {
                        if (now >= s.Protect || ((ulong)p.Buttons & 2049) != 0) s.Protect = 0;
                        pawn.TakesDamage = s.Protect == 0;
                    }
                    continue;
                }
                Lock(pawn, true);
                pawn.WeaponServices!.As<CCSPlayer_WeaponServices>().NextAttack = Server.CurrentTime + .06f;
                if (players.Any(x => !x.PawnIsAlive || x.PlayerPawn.Value?.AbsOrigin == null)) continue;
                if (s.Flight == null)
                {
                    s.Protect = 0;
                    s.Pending = false;
                    s.Flight = new Arc(s.Waiting ? s.Origin : Position(p), s.Home, now, clock.Seconds + 5);
                    RestoreScore(p, s);
                    s.RestoreExtended?.Invoke(p);
                }
                pawn.Teleport(s.Flight.Point(now), null, Vector3.Zero);
                // Movement starts together. Spread inventory work over the flight, before C4 issue.
                if (!s.Restocked && (Server.TickCount >= nextRestock || now >= clock.Seconds + 3.75))
                {
                    Equip(p, s);
                    s.Restocked = true;
                    nextRestock = Server.TickCount + (id == 2 ? 4 : 2);
                }
            }
            if (!recall) { Mechanics(players, now); return; }
            int duration = clock.LiveSeconds(id == 4 ? 1.75 : 1);
            if (!issued && now >= clock.Seconds + 4 && players.All(p => p.PawnIsAlive))
            {
                var terrorists = players.Where(p => p.TeamNum == 2).ToArray();
                if (terrorists.Length > 0)
                {
                    Clock(duration + 1);
                    Set("mp_give_player_c4", 1);
                    terrorists[Random.Shared.Next(terrorists.Length)].GiveNamedItem("weapon_c4");
                    issued = true;
                }
            }
            if (clock.At(now) != Stage.Live) return;
            if (Utilities.FindAllEntitiesByDesignerName<CC4>("weapon_c4").Count(c => c.IsValid) != 1 ||
                !players.Any(p => p.TeamNum == 2 && p.PlayerPawn.Value?.WeaponServices?.MyWeapons.Any(w => w.Value?.DesignerName == "weapon_c4") == true))
                throw new InvalidOperationException("归位后未找到 C4 持有人");
            foreach (var p in players.Where(p => p.PawnIsAlive)) Lock(p.PlayerPawn.Value!, false);
            Clock(duration);
            var carrier = players.FirstOrDefault(p => p.TeamNum == 2 &&
                p.PlayerPawn.Value?.WeaponServices?.MyWeapons.Any(w => w.Value?.DesignerName == "weapon_c4") == true);
            ChaosChat.Global($"爆破开始 · 不再复活。{carrier?.PlayerName} 携带 C4，T 安包，CT 阻止或拆包。");
            nextClock = 0;
            RestoreDrops();
            Set("mp_ignore_round_win_conditions", 0);
            live = true;
            recall = false;
        }
        public void Dispose()
        {
            timer.Stop();
            static void Cleanup(Action action)
            {
                try { action(); }
                catch (Exception error) { Console.Error.WriteLine("[草台杯] 完整玩法清理失败：" + error); }
            }
            Cleanup(ReleaseRedLocks);
            Cleanup(ReleaseEquipment);
            if (endIceShopping != null) Cleanup(endIceShopping);
            foreach (var key in ice.Keys.ToArray()) Cleanup(() => RemoveIce(key));
            while (temporary.TryPop(out var reset)) Cleanup(reset);
            while (undo.TryPop(out var restore)) Cleanup(restore);
            Cleanup(ClearBoards);
            if (black) Cleanup(() => Fade(false));
            Cleanup(() => ExpireLines(double.PositiveInfinity));
            Cleanup(RemoveHud);
            Cleanup(ResetSizes);
            foreach (var p in Players().Where(p => p.PawnIsAlive && lives.ContainsKey(p.EntityHandle.Raw)))
            {
                if (!live && !Timed(id)) Cleanup(() => { var state = lives[p.EntityHandle.Raw]; RestoreScore(p, state); state.RestoreExtended?.Invoke(p); });
                if (id is 5 or 12 && p.PlayerPawn.Value!.VelocityModifier is 1.2f or 1.6f)
                    CaorenCup.Contracts.CaorenCupPlayerMovement.SetMultiplier(p.PlayerPawn.Value!, 1);
                if (recall || State(p).Punished || State(p).Frozen || State(p).Casting || State(p).Controlled) Lock(p.PlayerPawn.Value!, false);
                else if ((!live || State(p).Shield) && lives[p.EntityHandle.Raw].Protect > 0) p.PlayerPawn.Value!.TakesDamage = true;
            }
        }
    }
}
