using System.Globalization;
using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Memory;
using CounterStrikeSharp.API.Modules.Memory.DynamicFunctions;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;
using Vector3 = System.Numerics.Vector3;

namespace CaorenCup.Gamemodes.Deathmatch;

public sealed class DeathmatchPlugin : BasePlugin, ICaorenCupWaitingModeProvider
{
    private const int BuyMoney = 160000;
    private const int InfiniteReserve = 2;
    // CS2's native round-clock HUD bit, separate from radar, health and chat.
    private const uint HideRoundClock = 1u << 5;
    private readonly PurchasedLoadouts _loadouts = new();
    private readonly HashSet<ulong> _weaponPrompted = [];
    private readonly Dictionary<ulong, Vector3> _lastSpawn = [];
    private Vector3[]? _spawnPoints;
    private readonly HashSet<uint> _clockHiddenOn = [];
    private (uint Proxy, int Duration)? _originalClock;
    private int? _originalInfiniteAmmo;
    private bool _purchaseHookInstalled;
    private bool _active;
    private int _generation;

    internal readonly record struct Loadout(string? Primary, string? Secondary);
    internal readonly record struct SpawnWeapon(string ClassName, gear_slot_t Slot);

    internal sealed class PurchasedLoadouts
    {
        private readonly Dictionary<(ulong SteamId, CsTeam Team), Loadout> _purchases = [];

        internal Loadout ForSpawn(ulong steamId, CsTeam team) => _purchases.GetValueOrDefault((steamId, team));

        internal bool Remember(ulong steamId, CsTeam team, string weapon)
        {
            var name = weapon.StartsWith("weapon_", StringComparison.Ordinal) ? weapon[7..] : weapon;
            var current = ForSpawn(steamId, team);
            switch (name)
            {
                case "glock" or "tec9" when team != CsTeam.Terrorist:
                case "usp_silencer" or "hkp2000" or "fiveseven" when team != CsTeam.CounterTerrorist:
                case "ak47" or "galilar" or "sg556" or "g3sg1" or "mac10" or "sawedoff" when team != CsTeam.Terrorist:
                case "m4a1" or "m4a1_silencer" or "famas" or "aug" or "scar20" or "mp9" or "mag7" when team != CsTeam.CounterTerrorist:
                    return false;
                case "usp_silencer" or "hkp2000" or "glock" or "p250" or "elite" or "fiveseven" or "tec9" or "cz75a" or "deagle" or "revolver":
                    current = current with { Secondary = "weapon_" + name };
                    break;
                case "ak47" or "m4a1" or "m4a1_silencer" or "famas" or "galilar" or "aug" or "sg556" or "ssg08" or "awp" or "scar20" or "g3sg1"
                    or "nova" or "xm1014" or "mag7" or "sawedoff" or "m249" or "negev" or "mac10" or "mp9" or "mp7" or "mp5sd" or "ump45" or "p90" or "bizon":
                    current = current with { Primary = "weapon_" + name };
                    break;
                default:
                    return false;
            }
            _purchases[(steamId, team)] = current;
            return true;
        }
    }

    public override string ModuleName => "Caotai Cup 死斗";
    public override string ModuleVersion => "2.10.0";
    public override string ModuleAuthor => "GrassBl0ck + AI";

    public GameModeDescriptor Descriptor => Mode;
    public static GameModeDescriptor Mode { get; } = new(
        "deathmatch", "自由死斗", "CaorenCupGamemode_Deathmatch", [], null, 0,
        [
            Fixed("mp_teammates_are_enemies", "1"),
            Fixed("mp_ignore_round_win_conditions", "1"),
            Fixed("mp_autoteambalance", "0"),
            Fixed("mp_limitteams", "0"),
            Fixed("mp_timelimit", "0"),
            Fixed("mp_freezetime", "0"),
            Fixed("mp_respawn_on_death_ct", "1"),
            Fixed("mp_respawn_on_death_t", "1"),
            Fixed("mp_use_respawn_waves", "0"),
            Fixed("mp_randomspawn", "1"),
            Fixed("mp_randomspawn_dist", "1"),
            Fixed("mp_randomspawn_los", "1"),
            Fixed("mp_give_player_c4", "0"),
            Fixed("mp_free_armor", "2"),
            Fixed("mp_death_drop_gun", "0"),
            Fixed("mp_buy_anywhere", "1"),
            // The engine's native purchase window is independent of the disabled round clock.
            Fixed("mp_buytime", "31536000"),
            Fixed("mp_buy_allow_guns", "255"),
            Fixed("mp_buy_allow_grenades", "0"),
            Fixed("mp_weapons_allow_zeus", "0"),
            Fixed("mp_weapons_allow_typecount", "-1"),
            Fixed("mp_startmoney", "160000"),
            Fixed("mp_maxmoney", "160000"),
            Fixed("mp_warmup_online_enabled", "0"),
            Fixed("mp_warmup_offline_enabled", "0"),
            Fixed("mp_warmuptime_all_players_connected", "0"),
            Fixed("mp_warmup_pausetimer", "0"),
            Fixed("bot_quota", "0")
        ], ConfigFileName: "default_deathmatch.cfg") { WaitingOnly = true };

    private static GameModeCvarDefinition Fixed(string name, string value) =>
        new(name, GameModeCvarType.Integer, value, value, value, WebEditable: false, GameEditable: false);

    internal static void RehearseSpawn()
    {
        var points = Enumerable.Range(0, 64).Select(i => new Vector3(400 + 20 * i, 0, 0)).ToArray();
        DeathmatchSpawns.Choose(points, 4, [new(Vector3.Zero, 64)], Vector3.UnitX,
            point => new(point, 0), (_, _) => true, new Random(291));
        var purchases = new PurchasedLoadouts();
        purchases.Remember(1, CsTeam.Terrorist, "weapon_ak47");
        PlanSpawnLoadout(purchases.ForSpawn(1, CsTeam.Terrorist), []);
    }

    public override void Load(bool hotReload)
    {
        // Waiting modes have no countdown. Finish before registering the first spawn.
        var setup = new WarmupPlan([RehearseSpawn], typeof(DeathmatchPlugin), typeof(DeathmatchSpawns));
        setup.PrepareImmediately();
        CaorenCupGameModeRegistry.Register(this);
        RegisterEventHandler<EventPlayerDeath>(OnPlayerDeath);
        RegisterEventHandler<EventPlayerSpawn>(OnPlayerSpawn);
        RegisterEventHandler<EventItemPurchase>(OnItemPurchase);
        try
        {
            VirtualFunctions.CCSPlayer_ItemServices_CanAcquireFunc.Hook(FilterPurchase, HookMode.Post);
            _purchaseHookInstalled = true;
        }
        catch (Exception error)
        {
            Logger.LogWarning(error, "自由死斗的装备购买限制未能完整启用；原生投掷物和宙斯限制仍然生效。");
        }
        AddTimer(0.25f, UpdateClock, TimerFlags.REPEAT);
        RegisterListener<Listeners.OnMapStart>(_ => PrepareSpawns());
        RegisterListener<Listeners.OnMapEnd>(() =>
        {
            // Core reapplies the waiting mode on the next map's first world update.
            // Only a successful OnLiveStarted may resume events and the repeating clock.
            _active = false;
            ClearMap();
            InvalidatePendingActions();
        });
        if (hotReload) PrepareSpawns();
    }

    public override void Unload(bool hotReload)
    {
        _active = false;
        ClearMap();
        if (_purchaseHookInstalled)
        {
            VirtualFunctions.CCSPlayer_ItemServices_CanAcquireFunc.Unhook(FilterPurchase, HookMode.Post);
            _purchaseHookInstalled = false;
        }
        RestoreInfiniteAmmo();
        InvalidatePendingActions();
        CaorenCupGameModeRegistry.Unregister(this);
    }

    public GameModeResult ValidateStart(GameModeStartRequest request, GameModeRuntimeContext context) =>
        GameModeResult.Ok("自由死斗已就绪。");

    public GameModeResult OnWarmupStarted(GameModeRuntimeContext context) => OnLiveStarted(context);

    public GameModeResult OnLiveStarted(GameModeRuntimeContext context)
    {
        var infiniteAmmo = ConVar<int>.Find("sv_infinite_ammo");
        if (infiniteAmmo is not { Type: ConVarType.Int32 })
            return GameModeResult.Fail("服务器缺少死斗备弹设置。");
        int before = infiniteAmmo.Value;
        if (before != InfiniteReserve)
        {
            // The console command is cheat-protected. Set this one setting without enabling sv_cheats.
            _originalInfiniteAmmo = before;
            infiniteAmmo.Value = InfiniteReserve;
            if (infiniteAmmo.Value != InfiniteReserve)
                return GameModeResult.Fail("死斗的无限备弹设置未能生效。");
        }
        _generation++;
        _active = true;
        ResetSpawns();
        _weaponPrompted.Clear();
        context.ExecuteServerCommand("bot_kick");
        context.ExecuteServerCommand("mp_warmup_end");
        context.ExecuteServerCommand("mp_restartgame 1");
        return GameModeResult.Ok("自由死斗已启动，使用游戏内购买菜单选枪。");
    }

    public GameModeResult OnStopped(GameModeRuntimeContext context)
    {
        _active = false;
        RestoreInfiniteAmmo();
        InvalidatePendingActions();
        return GameModeResult.Ok("已停止自由死斗。");
    }

    private void RestoreInfiniteAmmo()
    {
        if (_originalInfiniteAmmo is { } before &&
            ConVar<int>.Find("sv_infinite_ammo") is { Type: ConVarType.Int32 } infiniteAmmo &&
            infiniteAmmo.Value == InfiniteReserve)
            infiniteAmmo.Value = before;
        _originalInfiniteAmmo = null;
    }

    private void InvalidatePendingActions()
    {
        _generation++;
        ResetSpawns();
        foreach (var handle in _clockHiddenOn)
        {
            if (new CHandle<CBasePlayerPawn>(handle).Value is not { IsValid: true } pawn) continue;
            pawn.HideHUD &= ~HideRoundClock;
            Utilities.SetStateChanged(pawn, "CBasePlayerPawn", "m_iHideHUD");
        }
        _clockHiddenOn.Clear();
        if (_originalClock is { } clock && new CHandle<CCSGameRulesProxy>(clock.Proxy).Value is { IsValid: true } proxy
            && proxy.GameRules is { RoundTime: 0 } rules)
        {
            rules.RoundTime = clock.Duration;
            Utilities.SetStateChanged(proxy, "CCSGameRulesProxy", "m_pGameRules");
        }
        _originalClock = null;
    }

    private void UpdateClock()
    {
        if (!_active) return;
        var players = Utilities.GetPlayers();
        _clockHiddenOn.RemoveWhere(handle => new CHandle<CBasePlayerPawn>(handle).Value is not { IsValid: true });
        foreach (var player in players)
        {
            if (IsPlaying(player) && player.PawnIsAlive &&
                player.PlayerPawn.Value is { IsValid: true } pawn)
                HideClock(pawn);
        }

        var proxy = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules").FirstOrDefault();
        if (proxy?.GameRules is not { } rules) return;
        if (rules.WarmupPeriod)
        {
            // A server hibernating before its first join can still retain an old warmup state.
            if (players.Any(IsPlaying)) Server.ExecuteCommand("mp_warmup_end");
            return;
        }
        if (rules.RoundTime == 0) return;
        _originalClock = (proxy.EntityHandle.Raw, rules.RoundTime);
        rules.RoundTime = 0;
        Utilities.SetStateChanged(proxy, "CCSGameRulesProxy", "m_pGameRules");
    }

    private void HideClock(CBasePlayerPawn pawn)
    {
        if ((pawn.HideHUD & HideRoundClock) != 0) return;
        _clockHiddenOn.Add(pawn.EntityHandle.Raw);
        pawn.HideHUD |= HideRoundClock;
        Utilities.SetStateChanged(pawn, "CBasePlayerPawn", "m_iHideHUD");
    }

    private static bool IsPlaying(CCSPlayerController? player) =>
        player is { IsValid: true, IsBot: false, IsHLTV: false, SteamID: not 0,
            Team: CsTeam.CounterTerrorist or CsTeam.Terrorist };

    private static bool IsPurchase(AcquireMethod method) => method is AcquireMethod.Buy or AcquireMethod.BuyWithCtrl;

    internal static AcquireResult ApplyPurchasePolicy(AcquireResult native, AcquireMethod method, gear_slot_t? slot)
    {
        if (native != AcquireResult.Allowed || !IsPurchase(method)) return native;
        return slot is gear_slot_t.GEAR_SLOT_RIFLE or gear_slot_t.GEAR_SLOT_PISTOL
            ? native : AcquireResult.NotAllowedByProhibition;
    }

    private HookResult FilterPurchase(DynamicHook hook)
    {
        if (!_active) return HookResult.Continue;
        var method = hook.GetParam<AcquireMethod>(2);
        var native = hook.GetReturn<AcquireResult>();
        if (native != AcquireResult.Allowed || !IsPurchase(method)) return HookResult.Continue;

        var item = hook.GetParam<CEconItemView>(1);
        var data = item is { Handle: not 0, ItemDefinitionIndex: not 0 }
            ? VirtualFunctions.GetCSWeaponDataFromKey(1, item.ItemDefinitionIndex.ToString(CultureInfo.InvariantCulture))
            : null;
        var allowed = ApplyPurchasePolicy(native, method, data is { Handle: not 0 } ? data.GearSlot : null);
        if (allowed == native) return HookResult.Continue;
        hook.SetReturn(allowed);
        return HookResult.Handled;
    }

    private static void RewardKill(CCSPlayerController attacker)
    {
        if (attacker.PlayerPawn.Value is not { IsValid: true, Health: > 0 } pawn) return;
        var healed = Math.Min(pawn.MaxHealth, pawn.Health + 25);
        if (healed > pawn.Health)
        {
            pawn.Health = healed;
            Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iHealth");
        }
        RestoreArmor(pawn);
        if (pawn.WeaponServices?.ActiveWeapon.Value is { IsValid: true } gun)
            CaorenCupWeaponAmmo.AddClip(gun, CaorenCupWeaponAmmo.Capacity(gun));
    }

    private static void RestoreArmor(CCSPlayerPawn pawn)
    {
        if (pawn.ArmorValue != 100)
        {
            pawn.ArmorValue = 100;
            Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_ArmorValue");
        }
        if (pawn.ItemServices?.As<CCSPlayer_ItemServices>() is { HasHelmet: false } items)
            items.HasHelmet = true;
    }

    private HookResult OnPlayerDeath(EventPlayerDeath ev, GameEventInfo info)
    {
        if (!_active || ev.Userid is not { } victim || !IsPlaying(victim)) return HookResult.Continue;
        if (ev.Attacker is { } attacker && IsPlaying(attacker) && attacker.SteamID != victim.SteamID)
            RewardKill(attacker);
        return HookResult.Continue;
    }

    private void ResetSpawns()
    {
        _lastSpawn.Clear();
    }

    private int _mapRevision;

    private void ClearMap()
    {
        _mapRevision++;
        _spawnPoints = null;
    }

    private void PrepareSpawns()
    {
        ClearMap();
        int revision = _mapRevision;
        Server.NextWorldUpdate(() =>
        {
            if (revision != _mapRevision) return;
            try { _spawnPoints = DeathmatchSpawns.ReadMap(); }
            catch (Exception error)
            {
                Logger.LogWarning(error, "自由死斗地图准备失败，使用原生出生点。");
            }
        });
    }

    private void PlacePlayer(ulong playerId, CCSPlayerPawn pawn)
    {
        try
        {
            if (_spawnPoints is not { Length: > 0 }) return;
            var population = 0;
            var others = new List<DeathmatchSpawns.Occupant>();
            foreach (var other in Utilities.GetPlayers())
            {
                if (!IsPlaying(other)) continue;
                population++;
                if (other.SteamID == playerId || !other.PawnIsAlive) continue;
                if (other.PlayerPawn.Value is not { IsValid: true } alive || alive.AbsOrigin is not { } feet) return;
                others.Add(new(new(feet.X, feet.Y, feet.Z), alive.ViewOffset.Z));
            }
            var landing = DeathmatchSpawns.Choose(_spawnPoints, population, others,
                _lastSpawn.TryGetValue(playerId, out var last) ? last : null,
                point => DeathmatchSpawns.Validate(point, pawn), DeathmatchSpawns.HasCover);
            if (landing is not { } spawn) return;
            var pos = spawn.Position;
            pawn.Teleport(new Vector(pos.X, pos.Y, pos.Z), new QAngle(0, spawn.Yaw, 0), new Vector(0, 0, 0));
            _lastSpawn[playerId] = pos;
        }
        catch (Exception error)
        {
            _spawnPoints = [];
            Logger.LogWarning(error, "自由死斗选点异常，本次死斗暂用地图原生出生点。");
        }
    }

    private HookResult OnPlayerSpawn(EventPlayerSpawn ev, GameEventInfo info)
    {
        if (!_active || ev.Userid is not { } player || !IsPlaying(player)
            || player.PlayerPawn.Value is not { IsValid: true } spawnedPawn) return HookResult.Continue;
        var playerId = player.SteamID;
        var life = spawnedPawn.EntityHandle.Raw;
        var team = player.Team;
        var generation = _generation;
        Server.NextFrame(() =>
        {
            if (!_active || generation != _generation || !IsPlaying(player) || player.SteamID != playerId || !player.PawnIsAlive
                || player.PlayerPawn.Value is not { IsValid: true } pawn || pawn.EntityHandle.Raw != life) return;
            if (player.Team != team) return;
            PlacePlayer(playerId, pawn);
            HideClock(pawn);
            var loadout = _loadouts.ForSpawn(playerId, player.Team);
            RestorePurchasedLoadout(player, pawn, loadout);
            RefillWallet(player);
            RestoreArmor(pawn);
            if (_weaponPrompted.Add(playerId))
                CaorenCupChat.PrintToChat(player, "自由死斗：按 B 购买本阵营枪械，备弹无限，仍需换弹。击杀回 25 点生命，并补满护甲和当前弹匣。");
        });
        return HookResult.Continue;
    }

    private HookResult OnItemPurchase(EventItemPurchase ev, GameEventInfo _)
    {
        if (!_active || ev.Userid is not { } player || !IsPlaying(player)
            || !_loadouts.Remember(player.SteamID, player.Team, ev.Weapon)) return HookResult.Continue;

        var playerId = player.SteamID;
        var generation = _generation;
        Server.NextFrame(() =>
        {
            if (_active && generation == _generation && IsPlaying(player) && player.SteamID == playerId)
                RefillWallet(player);
        });
        return HookResult.Continue;
    }

    private static void RefillWallet(CCSPlayerController player)
    {
        if (player.InGameMoneyServices is not { } wallet || wallet.Account == BuyMoney) return;
        wallet.Account = BuyMoney;
        Utilities.SetStateChanged(player, "CCSPlayerController", "m_pInGameMoneyServices");
    }

    internal static string[]? PlanSpawnLoadout(Loadout loadout, IReadOnlyList<SpawnWeapon> current)
    {
        var resulting = current.ToList();
        Replace(loadout.Primary, gear_slot_t.GEAR_SLOT_RIFLE);
        Replace(loadout.Secondary, gear_slot_t.GEAR_SLOT_PISTOL);
        if (resulting.SequenceEqual(current)) return null;

        return resulting.Select(weapon => weapon.Slot == gear_slot_t.GEAR_SLOT_KNIFE
            ? "weapon_knife" : weapon.ClassName).ToArray();

        void Replace(string? name, gear_slot_t slot)
        {
            if (name is null) return;
            var position = resulting.FindIndex(weapon => weapon.Slot == slot);
            if (position < 0) resulting.Add(new(name, slot));
            else resulting[position] = new(name, slot);
        }
    }

    private static void RestorePurchasedLoadout(CCSPlayerController player, CCSPlayerPawn pawn, Loadout loadout)
    {
        if (loadout == default || pawn.WeaponServices is not { } inventory) return;
        var current = new List<SpawnWeapon>();
        foreach (var handle in inventory.MyWeapons)
        {
            if (handle.Value is not { IsValid: true } weapon ||
                weapon.As<CCSWeaponBase>().VData is not { Handle: not 0 } data ||
                !weapon.DesignerName.StartsWith("weapon_", StringComparison.Ordinal))
                return; // Do not strip a spawn inventory we cannot reconstruct.
            current.Add(new(weapon.DesignerName, data.GearSlot));
        }

        if (PlanSpawnLoadout(loadout, current) is not { } replacement) return;

        // Let native item services detach the complete inventory, as in Duel.
        // Never schedule Kill on a weapon that was just detached from a live pawn.
        player.RemoveWeapons();
        foreach (var weapon in replacement)
            player.GiveNamedItem(weapon);
    }
}
