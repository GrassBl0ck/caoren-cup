using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Gamemodes.Random;

public static class RandomGrenadeCapacity
{
    public const int DefaultTotal = 4;
    public const int DefaultFlashbangs = 2;
    public const int DefaultPerType = 1;
    public const int MaximumTotal = 20;
    public const int MaximumPerType = 10;

    public static (int Total, int PerType) Limit(int total, int perType) =>
        (Math.Clamp(total, 1, MaximumTotal), Math.Clamp(perType, 1, MaximumPerType));

    public static (int Total, int PerType) Get(string weapon, int reserveLevel, int nukeLevel)
    {
        var reserve = Math.Clamp(reserveLevel, 0, 9);
        var perType = weapon == "weapon_flashbang" ? DefaultFlashbangs + 2 * reserve : DefaultPerType + reserve;
        if (weapon == "weapon_hegrenade") perType += Math.Clamp(nukeLevel, 0, 2);
        return Limit(DefaultTotal + 4 * reserve, perType);
    }

    public static (int Total, int Flash, int Other) ClientLimits(int reserveLevel, int nukeLevel)
    {
        var flash = Get("weapon_flashbang", reserveLevel, nukeLevel);
        // Clients have one shared non-flash setting; the server still enforces each type separately.
        return (flash.Total, flash.PerType, Get("weapon_hegrenade", reserveLevel, nukeLevel).PerType);
    }

    public static AcquireResult ResolveAcquisition(AcquireResult native, (int Total, int PerType) carried,
        (int Total, int PerType) capacity)
    {
        if (native is not (AcquireResult.Allowed or AcquireResult.ReachedGrenadeTypeLimit or AcquireResult.ReachedGrenadeTotalLimit))
            return native;
        if (carried.Total >= capacity.Total) return AcquireResult.ReachedGrenadeTotalLimit;
        return carried.PerType >= capacity.PerType ? AcquireResult.ReachedGrenadeTypeLimit : AcquireResult.Allowed;
    }
}

public sealed partial class CaorenCupRandomPlugin
{
    private readonly Dictionary<uint, (int Total, int Flash, int Other)> _sentGrenadeLimits = new();

    private void SyncGrenadeLimits(CCSPlayerController player, string id)
    {
        if (!OnlineHuman(player)) return;
        var limits = RandomGrenadeCapacity.ClientLimits(_match.Level(id, RandomCatalog.GrenadeReserve),
            _match.Level(id, RandomCatalog.Nuke));
        var handle = player.EntityHandle.Raw;
        if (_sentGrenadeLimits.TryGetValue(handle, out var previous) && previous == limits) return;
        SendGrenadeLimits(player, limits);
        _sentGrenadeLimits[handle] = limits;
    }

    private static void SendGrenadeLimits(CCSPlayerController player, (int Total, int Flash, int Other) limits)
    {
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        player.ReplicateConVar("ammo_grenade_limit_total", limits.Total.ToString(culture));
        player.ReplicateConVar("ammo_grenade_limit_flashbang", limits.Flash.ToString(culture));
        player.ReplicateConVar("ammo_grenade_limit_default", limits.Other.ToString(culture));
    }

    private void ClearGrenadeLimitReplication()
    {
        if (_sentGrenadeLimits.Count == 0) return;
        var previouslySent = _sentGrenadeLimits.Keys.ToHashSet();
        _sentGrenadeLimits.Clear();
        // GameModeRuntime restores the saved engine ConVars after the provider stops.
        Server.NextWorldUpdate(() =>
        {
            if (IsRunning) return;
            var limits = (
                ConVar.Find("ammo_grenade_limit_total")?.GetPrimitiveValue<int>() ?? RandomGrenadeCapacity.DefaultTotal,
                ConVar.Find("ammo_grenade_limit_flashbang")?.GetPrimitiveValue<int>() ?? RandomGrenadeCapacity.DefaultFlashbangs,
                ConVar.Find("ammo_grenade_limit_default")?.GetPrimitiveValue<int>() ?? RandomGrenadeCapacity.DefaultPerType);
            foreach (var player in Utilities.GetPlayers().Where(OnlineHuman))
                if (previouslySent.Contains(player.EntityHandle.Raw)) SendGrenadeLimits(player, limits);
        });
    }

    private (int Total, int PerType) GrenadeCapacity(CCSPlayerController player, string weapon)
    {
        var id = Id(player);
        return RandomGrenadeCapacity.Get(weapon, _match.Level(id, RandomCatalog.GrenadeReserve), _match.Level(id, RandomCatalog.Nuke));
    }

    private bool TryGiveRandomGrenade(CCSPlayerController player, string weapon)
    {
        var limits = GrenadeCapacity(player, weapon);
        return CaorenCupGrenadeSupply.TryGive(player, weapon, limits.Total, limits.PerType);
    }

    private readonly Dictionary<uint, IReadOnlyDictionary<string, int>> _deathInventory = new();
    private readonly HashSet<(uint Pawn, string Weapon, int Tick)> _throws = [];
    private readonly HashSet<(uint Pawn, uint Weapon, int Tick)> _shots = [];
    private sealed record ManualSmoke(CHandle<CSmokeGrenadeProjectile> Handle, string Owner, int Round);
    private readonly Dictionary<uint, ManualSmoke> _manualSmokes = new();

    private void TrackManualSmoke(CEntityInstance entity)
    {
        if (entity.DesignerName != "smokegrenade_projectile") return;
        var handle = new CHandle<CSmokeGrenadeProjectile>(entity.EntityHandle.Raw);
        var round = _match.Round;
        Server.NextFrame(() =>
        {
            var smoke = handle.Value;
            if (!IsRunning || !_match.RoundOpen || _match.Round != round || smoke is not { IsValid: true } || _generatedProjectiles.ContainsKey(handle.Raw)) return;
            var owner = Controller(smoke.Thrower.Value);
            if (Participant(owner)) _manualSmokes[handle.Raw] = new(handle, Id(owner!), _match.Round);
        });
    }

    private void SmokeKillSupply(CCSPlayerController killer, CCSPlayerController victim)
    {
        if (!killer.PawnIsAlive || victim.PlayerPawn.Value?.AbsOrigin is not { } origin) return;
        var id = Id(killer);
        if (_match.Level(id, "smoke_supply") == 0) return;
        var point = new Vector(origin.X, origin.Y, origin.Z + 36);
        var insideOwnSmoke = _manualSmokes.Values.Any(item => item.Owner == id && item.Round == _match.Round &&
            item.Handle.Value is { IsValid: true, DidSmokeEffect: true } smoke && CaorenCupNativeEngine.SmokeContains(smoke, point));
        if (insideOwnSmoke) Effect(id, "smoke_supply", 1, 0,
            () => TryGiveRandomGrenade(killer, "weapon_smokegrenade"), channel: "kill");
    }

    private bool GiveRoundSupplies(CCSPlayerController player, string? only = null)
    {
        if (!player.PawnIsAlive) return false;
        var id = Id(player);
        var granted = false;
        if (only is null or "smoke_supply")
            granted |= Effect(id, "smoke_supply", 1, 0, () => TryGiveRandomGrenade(player, "weapon_smokegrenade"), channel: "round");
        if (only is null or "arsenal") granted |= Effect(id, "arsenal", 1, 0, () =>
        {
            var success = false;
            foreach (var weapon in CaorenCupGrenadeSupply.Types.Take(3))
                success |= TryGiveRandomGrenade(player, weapon);
            return success;
        }, channel: "round");
        return granted;
    }

    private HookResult OnManualThrow(EventGrenadeThrown e, GameEventInfo info)
    {
        var player = e.Userid;
        if (!IsRunning || !_match.RoundOpen || !Participant(player) || !player!.PawnIsAlive) return HookResult.Continue;
        var weapon = e.Weapon.StartsWith("weapon_", StringComparison.Ordinal) ? e.Weapon : "weapon_" + e.Weapon;
        if (!_throws.Add((player.PlayerPawn.Raw, weapon, Server.TickCount))) return HookResult.Continue;
        var id = Id(player);
        _referenceCloak.Remove(player.PlayerPawn.Raw);
        if (weapon == "weapon_hegrenade") PayForBloodGrenade(player);
        if (weapon == "weapon_decoy") TrackPearlThrow(player);
        if ((weapon is "weapon_molotov" or "weapon_incgrenade") && _match.Level(id, RandomCatalog.FireFeast) > 0)
            SpawnFireFeast(player, weapon);
        var pawn = player.PlayerPawn.Raw;
        var round = _match.Round;
        var candidates = new[] { "grenade_refund", "flash_to_he", "he_supply", "arsenal" }
            .Where(key => _match.Level(id, key) > 0)
            .ToDictionary(key => key, key => _match.Usage(id, key).Generation);
        bool StillOwned(string key) => candidates.TryGetValue(key, out var generation) &&
            _match.Level(id, key) > 0 && _match.Usage(id, key).Generation == generation;
        // 等投掷动作完成后补给，沿用原弹药模块的延后发放方式。
        AddTimer(0.1f, () =>
        {
            if (!IsRunning || !_match.RoundOpen || _match.Round != round || !player.IsValid || !player.PawnIsAlive || player.PlayerPawn.Raw != pawn) return;
            if (weapon == "weapon_hegrenade" && StillOwned("grenade_refund") && Effect(id, "grenade_refund", 1, 0,
                () => TryGiveRandomGrenade(player, "weapon_hegrenade"))) return;
            if (weapon == "weapon_flashbang" && StillOwned("flash_to_he") && Effect(id, "flash_to_he", 1, 0,
                () => TryGiveRandomGrenade(player, "weapon_hegrenade"))) return;
            if (weapon == "weapon_hegrenade" && StillOwned("he_supply") && _match.TryReserve(id, "he_supply", 3, 6, Server.CurrentTime, out var reservation))
            {
                AddTimer(0.9f, () =>
                {
                    if (!player.IsValid || !player.PawnIsAlive || player.PlayerPawn.Raw != pawn)
                    { _match.Cancel(reservation); return; }
                    var supplied = _match.Complete(reservation,
                        () => TryGiveRandomGrenade(player, "weapon_hegrenade"), Server.CurrentTime);
                    if (!supplied && StillOwned("arsenal")) ArsenalEmpty(player);
                }, TimerFlags.STOP_ON_MAPCHANGE);
                return;
            }
            if (StillOwned("arsenal")) ArsenalEmpty(player);
        }, TimerFlags.STOP_ON_MAPCHANGE);
        return HookResult.Continue;
    }

    private void ArsenalEmpty(CCSPlayerController player)
    {
        if (player.PlayerPawn.Value is not { } pawn || CaorenCupGrenadeSupply.Inventory(pawn).Values.Sum() > 0) return;
        Effect(Id(player), "arsenal", 1, 0, () => TryGiveRandomGrenade(player, "weapon_hegrenade"), channel: "empty");
    }

    private HookResult OnShot(EventWeaponFire e, GameEventInfo info)
    {
        var player = e.Userid;
        if (!IsRunning || !_match.RoundOpen || !Participant(player) || !player!.PawnIsAlive)
            return HookResult.Continue;
        _referenceCloak.Remove(player.PlayerPawn.Raw);
        if (IsKnife(e.Weapon))
        {
            ObserveKnifeSwing(player);
            return HookResult.Continue;
        }
        if (!CaorenCupDamageSources.IsGun(e.Weapon)) return HookResult.Continue;
        var weapon = player.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value;
        if (weapon is not { IsValid: true } || !_shots.Add((player.PlayerPawn.Raw, weapon.EntityHandle.Raw, Server.TickCount))) return HookResult.Continue;
        var id = Id(player);
        ApplyReferenceExtraTrajectories(player, weapon);
        var pawn = player.PlayerPawn.Raw;
        var round = _match.Round;
        var handle = new CHandle<CBasePlayerWeapon>(weapon.EntityHandle.Raw);
        var freePistolShot = Pistol(weapon) && _match.Level(id, RandomCatalog.PistolMaster) > 0;
        var candidates = new[] { "ammo_coupon", "magazine_repeat" }
            .Where(key => _match.Level(id, key) > 0)
            .ToDictionary(key => key, key => _match.Usage(id, key).Generation);
        // 下一帧读取引擎本次射击结算后的实际弹匣。
        Server.NextFrame(() =>
        {
            if (!IsRunning || !_match.RoundOpen || _match.Round != round || !player.IsValid ||
                !player.PawnIsAlive || player.PlayerPawn.Raw != pawn || handle.Value is not { IsValid: true } current ||
                player.PlayerPawn.Value?.WeaponServices?.MyWeapons.Any(item => item.Raw == handle.Raw) != true) return;
            bool StillOwned(string key) => candidates.TryGetValue(key, out var generation) &&
                _match.Level(id, key) > 0 && _match.Usage(id, key).Generation == generation;
            if (freePistolShot && _match.Level(id, RandomCatalog.PistolMaster) > 0)
                CaorenCupWeaponAmmo.AddClip(current, 1);
            var level = _match.Level(id, "ammo_coupon");
            if (StillOwned("ammo_coupon") && System.Random.Shared.NextDouble() < (level == 1 ? 0.20 : 0.40))
                CaorenCupWeaponAmmo.AddClip(current, 1);
            if (current.Clip1 == 0 && StillOwned("magazine_repeat"))
                Effect(id, "magazine_repeat", 1, 0, () => CaorenCupWeaponAmmo.AddClip(current, CaorenCupWeaponAmmo.Capacity(current)) > 0);
        });
        return HookResult.Continue;
    }

    private bool KillSupplies(CCSPlayerController killer, string? only = null)
    {
        if (!killer.PawnIsAlive) return false;
        var id = Id(killer);
        var granted = false;
        if (only is null or "kill_he")
            granted |= Effect(id, "kill_he", 2, 5, () => TryGiveRandomGrenade(killer, "weapon_hegrenade"));
        if (only is null or "kill_reload")
            granted |= Effect(id, "kill_reload", 2, 5, () => FillClip(killer));
        return granted;
    }

    private bool RescueTeam(CCSPlayerController victim, bool excludeTarget = false)
    {
        var id = Id(victim);
        var level = _match.Level(id, RandomCatalog.TeamRescue);
        if (level == 0) return false;
        return Effect(id, RandomCatalog.TeamRescue, 1, 0, () =>
        {
            var affected = false;
            foreach (var teammate in Utilities.GetPlayers().Where(Participant).Where(player =>
                         player.TeamNum == victim.TeamNum && player.PawnIsAlive && (!excludeTarget || player.Slot != victim.Slot)))
            {
                affected |= Heal(teammate.PlayerPawn.Value!, level == 1 ? 15 : 25) > 0;
                affected |= FillClip(teammate, level == 1 ? 0.25f : 0.4f);
            }
            return !excludeTarget || affected;
        });
    }

    private bool DeathSupplies(CCSPlayerController victim, bool useLiveInventory = false)
    {
        var pawn = victim.PlayerPawn.Value;
        if (pawn?.AbsOrigin is not { } origin) return false;
        var inventory = (useLiveInventory ? null : _deathInventory.GetValueOrDefault(pawn.EntityHandle.Raw))
            ?? CaorenCupGrenadeSupply.Inventory(pawn);
        var id = Id(victim);
        var applied = false;
        var legacy = CaorenCupGrenadeSupply.Types.Take(3).SelectMany(weapon => Enumerable.Repeat(weapon,
            inventory.GetValueOrDefault(weapon))).Take(2).ToArray();
        if (legacy.Length > 0)
            applied |= Effect(id, "legacy_double", 1, 0, () =>
        {
            var dropped = false;
            foreach (var weapon in legacy)
                dropped |= TryDropLegacyGrenade(weapon, origin);
            return dropped;
        });
        if (!useLiveInventory) ApplyReferenceDeathBlast(victim, origin);
        return applied;
    }

    private static bool TryDropLegacyGrenade(string weapon, Vector origin)
    {
        var definition = GrenadeDefinitions.FirstOrDefault(entry => entry.Value == weapon).Key;
        if (definition == 0) return false;
        var item = Utilities.CreateEntityByName<CCSWeaponBase>(weapon);
        if (item is not { IsValid: true }) return false;

        // DispatchSpawn can enter native weapon code before a post-spawn check runs.
        if (item.VData is not { Handle: not 0 })
            item.AcceptInput("ChangeSubclass", value: definition.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (!item.IsValid) return false;
        if (item.VData is not { Handle: not 0, GearSlot: gear_slot_t.GEAR_SLOT_GRENADES })
        {
            item.Remove();
            return false;
        }

        item.DispatchSpawn();
        if (!item.IsValid) return false;
        if (item.VData is not { Handle: not 0, GearSlot: gear_slot_t.GEAR_SLOT_GRENADES })
        {
            item.Remove();
            return false;
        }

        item.Teleport(new Vector(origin.X, origin.Y, origin.Z + 12), null, new Vector(0, 0, 40));
        return true;
    }
}
