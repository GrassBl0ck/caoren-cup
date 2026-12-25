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
    private const int RewardAllowance = 3;
    // HE, flash, smoke and fire have independent reward space. Decoys have purchase space only.
    internal const int EnginePerType = MaximumPerType + RewardAllowance;
    internal const int EngineTotal = 4 * EnginePerType + MaximumPerType;

    public static (int Total, int PerType) Limit(int total, int perType) =>
        (Math.Clamp(total, 1, MaximumTotal), Math.Clamp(perType, 1, MaximumPerType));

    public static (int Total, int PerType) Get(string weapon, int reserveLevel, int nukeLevel)
    {
        var (total, flash, other) = reserveLevel switch
        {
            <= 0 => (DefaultTotal, DefaultFlashbangs, DefaultPerType),
            1 => (8, 4, 2),
            2 => (14, 7, 5),
            _ => (20, 10, 10)
        };
        var perType = weapon == "weapon_flashbang" ? flash : other;
        if (weapon == "weapon_hegrenade") perType += Math.Clamp(nukeLevel, 0, 2);
        return Limit(total, perType);
    }

    public static (int Total, int Flash, int Other) ClientLimits(int reserveLevel, int nukeLevel)
    {
        var flash = Get("weapon_flashbang", reserveLevel, nukeLevel);
        // Clients have one shared non-flash setting; the server still enforces each type separately.
        return (flash.Total, flash.PerType, Get("weapon_hegrenade", reserveLevel, nukeLevel).PerType);
    }

    internal static (int Total, int PerType) ForReward(string weapon, (int Total, int PerType) purchase) =>
        weapon is "weapon_hegrenade" or "weapon_flashbang" or "weapon_smokegrenade" or "weapon_molotov" or "weapon_incgrenade"
            ? (EngineTotal, purchase.PerType + RewardAllowance)
            : purchase;

    internal static bool IsStockLimitOrAllowed(AcquireResult result) => result is
        AcquireResult.Allowed or AcquireResult.ReachedGrenadeTypeLimit or AcquireResult.ReachedGrenadeTotalLimit
            or AcquireResult.AlreadyPurchased;

    public static AcquireResult ResolveAcquisition(AcquireResult native, (int Total, int PerType) carried,
        (int Total, int PerType) capacity, AcquireMethod? liveMethod = null)
    {
        // A grenade's live purchase quota is based on stock in the backpack, not purchases this round.
        if (!IsStockLimitOrAllowed(native)) return native;
        if (native == AcquireResult.AlreadyPurchased && liveMethod is not (AcquireMethod.Buy or AcquireMethod.BuyWithCtrl))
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
                ConVar<int>.Find("ammo_grenade_limit_total")?.Value ?? RandomGrenadeCapacity.DefaultTotal,
                ConVar<int>.Find("ammo_grenade_limit_flashbang")?.Value ?? RandomGrenadeCapacity.DefaultFlashbangs,
                ConVar<int>.Find("ammo_grenade_limit_default")?.Value ?? RandomGrenadeCapacity.DefaultPerType);
            foreach (var player in Utilities.GetPlayers().Where(OnlineHuman))
                if (previouslySent.Contains(player.EntityHandle.Raw)) SendGrenadeLimits(player, limits);
        });
    }

    private (int Total, int PerType) GrenadeCapacity(CCSPlayerController player, string weapon)
    {
        var id = Id(player);
        return RandomGrenadeCapacity.Get(weapon, _match.Level(id, RandomCatalog.GrenadeReserve), _match.Level(id, RandomCatalog.Nuke));
    }

    // GiveNamedItem may re-enter CanAcquire/CanUse for the first grenade of a type.
    // Only the synchronous grant for this pawn and item may exceed the purchase cap.
    private (uint Pawn, string Weapon)? _grantingGrenade;

    private (int Total, int PerType) AcquisitionLimits(CCSPlayerController player, string weapon)
    {
        var purchase = GrenadeCapacity(player, weapon);
        return _grantingGrenade == (player.PlayerPawn.Raw, weapon)
            ? RandomGrenadeCapacity.ForReward(weapon, purchase)
            : purchase;
    }

    private bool TryGiveRandomGrenade(CCSPlayerController player, string weapon)
    {
        var limits = RandomGrenadeCapacity.ForReward(weapon, GrenadeCapacity(player, weapon));
        var previous = _grantingGrenade;
        _grantingGrenade = (player.PlayerPawn.Raw, weapon);
        try
        {
            return CaorenCupGrenadeSupply.TryGive(player, weapon, limits.Total, limits.PerType);
        }
        finally
        {
            _grantingGrenade = previous;
        }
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
        var round = _match.RoundId;
        Server.NextFrame(() =>
        {
            var smoke = handle.Value;
            if (!IsRunning || !_match.RoundOpen || _match.RoundId != round || smoke is not { IsValid: true } || _generatedProjectiles.ContainsKey(handle.Raw)) return;
            var owner = Controller(smoke.Thrower.Value);
            if (Participant(owner)) _manualSmokes[handle.Raw] = new(handle, Id(owner!), _match.Round);
        });
    }

    private bool GiveGrenades(CCSPlayerController player, string weapon, int count)
    {
        var granted = false;
        for (int i = 0; i < count; i++)
        {
            if (!TryGiveRandomGrenade(player, weapon)) break;
            granted = true;
        }
        return granted;
    }

    private bool GiveRoundSupplies(CCSPlayerController player, string? only = null, bool opening = false)
    {
        // Nothing enters the inventory until freeze ends: purchases can still be undone.
        if (only is not (null or "smoke_supply") || !player.PawnIsAlive ||
            !opening && Rules() is not { FreezePeriod: false, WarmupPeriod: false }) return false;
        var id = Id(player);
        var level = _match.Level(id, "smoke_supply");
        if (level <= 0 || !Effect(id, "smoke_supply", 1, 0, () => true, channel: "round")) return false;
        return GiveGrenades(player, "weapon_smokegrenade", level + 1);
    }

    private HookResult OnManualThrow(EventGrenadeThrown e, GameEventInfo info)
    {
        var player = e.Userid;
        if (!IsRunning || !_match.RoundOpen || !Participant(player) || !player!.PawnIsAlive) return HookResult.Continue;
        var weapon = e.Weapon.StartsWith("weapon_", StringComparison.Ordinal) ? e.Weapon : "weapon_" + e.Weapon;
        if (!_throws.Add((player.PlayerPawn.Raw, weapon, Server.TickCount))) return HookResult.Continue;
        var id = Id(player);
        BreakCloak(player);
        if (Capturing && weapon == "weapon_hegrenade") _match.Combat(id, "heThrows");
        if (weapon == "weapon_hegrenade") PayForBloodGrenade(player);
        if (weapon == "weapon_decoy") TrackPearlThrow(player);
        if ((weapon is "weapon_molotov" or "weapon_incgrenade") && _match.Level(id, RandomCatalog.FireFeast) > 0)
            SpawnFireFeast(player, weapon);
        var pawn = player.PlayerPawn.Raw;
        var round = _match.RoundId;
        var card = weapon switch
        {
            "weapon_hegrenade" => "grenade_refund",
            "weapon_flashbang" => "flash_to_he",
            "weapon_smokegrenade" => "smoke_supply",
            _ => null
        };
        if (card is null) return HookResult.Continue;
        var level = _match.Level(id, card);
        if (level <= 0) return HookResult.Continue;
        var delayedSmoke = card == "smoke_supply";
        if (!_match.TryUse(id, card, delayedSmoke ? 5 : card == "grenade_refund" ? 1 : int.MaxValue,
            0, Server.CurrentTime)) return HookResult.Continue;
        var generation = _match.Usage(id, card).Generation;
        var delay = delayedSmoke ? RandomReferenceRules.Tier(level, 15, 10, 5) : .1f;
        AddTimer(delay, () =>
        {
            if (!IsRunning || !_match.RoundOpen || _match.RoundId != round || !player.IsValid ||
                !player.PawnIsAlive || player.PlayerPawn.Raw != pawn ||
                !_match.StillOwnsRefund(id, card, generation)) return;
            string supply = delayedSmoke ? "weapon_smokegrenade" : "weapon_hegrenade";
            int before = CaorenCupGrenadeSupply.Inventory(player.PlayerPawn.Value!).GetValueOrDefault(supply);
            int wanted = card == "grenade_refund" ? level + 1 : 1;
            GiveGrenades(player, supply, wanted);
            if (Capturing)
            {
                int actual = CaorenCupGrenadeSupply.Inventory(player.PlayerPawn.Value!).GetValueOrDefault(supply) - before;
                _match.Combat(id, "supplied", actual, card);
                _match.Combat(id, "lost", wanted - actual, card);
            }
        }, TimerFlags.STOP_ON_MAPCHANGE);
        return HookResult.Continue;
    }

    private HookResult OnShot(EventWeaponFire e, GameEventInfo info)
    {
        var player = e.Userid;
        if (!IsRunning || !_match.RoundOpen || !Participant(player) || !player!.PawnIsAlive)
            return HookResult.Continue;
        if (CaorenCupDamageSources.IsGun(e.Weapon) || IsKnife(e.Weapon)) TraceAttack(player);
        BreakCloak(player);
        if (IsKnife(e.Weapon))
        {
            ObserveKnifeSwing(player);
            return HookResult.Continue;
        }
        if (!CaorenCupDamageSources.IsGun(e.Weapon)) return HookResult.Continue;
        var weapon = player.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value;
        if (weapon is not { IsValid: true } || !_shots.Add((player.PlayerPawn.Raw, weapon.EntityHandle.Raw, Server.TickCount))) return HookResult.Continue;
        var id = Id(player);
        StartTrace(player);
        ApplyReferenceExtraTrajectories(player, weapon);
        var refund = _match.CaptureShotRefund(id, Pistol(weapon));
        if (refund.Any) QueueShotRefund(player, weapon, id, refund);
        return HookResult.Continue;
    }

    private void QueueShotRefund(CCSPlayerController player, CBasePlayerWeapon weapon, string id, ShotRefund refund)
    {
        var pawn = player.PlayerPawn.Raw;
        var round = _match.RoundId;
        var handle = new CHandle<CBasePlayerWeapon>(weapon.EntityHandle.Raw);
        // 下一帧读取引擎本次射击结算后的实际弹匣。
        Server.NextFrame(() =>
        {
            if (!IsRunning || !_match.RoundOpen || _match.RoundId != round || !player.IsValid ||
                !player.PawnIsAlive || player.PlayerPawn.Raw != pawn || handle.Value is not { IsValid: true } current ||
                player.PlayerPawn.Value?.WeaponServices?.MyWeapons.Any(item => item.Raw == handle.Raw) != true) return;
            if (refund.FreePistol && _match.Level(id, RandomCatalog.PistolMaster) > 0)
                CaorenCupWeaponAmmo.AddClip(current, 1);
            else if (_match.StillOwnsRefund(id, "ammo_coupon", refund.AmmoCoupon) &&
                System.Random.Shared.NextDouble() < RandomOrdnance.RefundChance(_match.Level(id, "ammo_coupon")))
            {
                int actual = CaorenCupWeaponAmmo.AddClip(current, 1);
                if (Capturing) _match.Combat(id, "returns", actual, "ammo_coupon");
            }
            if (current.Clip1 == 0 && _match.StillOwnsRefund(id, "magazine_repeat", refund.MagazineRepeat))
            {
                int added = 0;
                if (Effect(id, "magazine_repeat", 1, 0, () =>
                {
                    added = CaorenCupWeaponAmmo.AddClip(current, CaorenCupWeaponAmmo.Capacity(current));
                    return added > 0;
                }))
                    RecordCardFact(id, "magazine_repeat", "refillBullets", added);
            }
        });
    }

    private bool KillSupplies(CCSPlayerController killer, CCSPlayerController victim)
    {
        var id = Id(killer);
        var level = _match.Level(id, "kill_he");
        if (level == 0 || victim.PlayerPawn.Value?.AbsOrigin is not { } origin) return false;
        return Effect(id, "kill_he", 5, 0, () =>
        {
            bool any = false;
            for (int i = 0; i < level; i++)
            {
                var velocity = level == 1 ? new Vector(0, 0, 0) : new Vector(
                    System.Random.Shared.Next(-55, 56), System.Random.Shared.Next(-55, 56), 65);
                var delay = RandomOrdnance.CorpseDelay(level);
                var bomb = CreateHe(killer, new(origin.X, origin.Y, origin.Z + 12), "kill_he", delay, 1, 1, velocity);
                if (bomb == null) continue;
                if (!any) WarnArea(origin, 28, delay, System.Drawing.Color.OrangeRed, 1);
                any = true;
                bomb.Render = System.Drawing.Color.OrangeRed;
                Utilities.SetStateChanged(bomb, "CBaseModelEntity", "m_clrRender");
            }
            return any;
        });
    }

    private bool RescueTeam(CCSPlayerController victim, bool excludeTarget = false)
    {
        var id = Id(victim);
        var level = _match.Level(id, RandomCatalog.TeamRescue);
        if (level == 0) return false;
        // Quota belongs to the dead teammate, not the current pawn. A revival
        // therefore cannot contribute another stack, even with a new entity handle.
        return Effect(id, RandomCatalog.TeamRescue, 1, 0, () =>
        {
            var changes = new List<string>();
            foreach (var teammate in Utilities.GetPlayers().Where(Participant))
            {
                if (teammate.TeamNum != victim.TeamNum || teammate.Slot == victim.Slot || !teammate.PawnIsAlive) continue;
                var ally = Id(teammate);
                var current = Legacy(ally);
                if (current.Stacks >= 4) continue;
                _legacy[ally] = current.Add(level);
                if (Capturing)
                {
                    _match.MaxCombat(ally, "legacyStacks", _legacy[ally].Stacks);
                    _match.MaxCombat(ally, "layer", _legacy[ally].Stacks, RandomCatalog.TeamRescue);
                }
                ApplyPawnAttributes(teammate);
                FillClip(teammate, level == 1 ? 0.5f : 1);
                changes.Add($"{teammate.PlayerName} {current.Stacks + 1} 层");
            }
            if (changes.Count != 0) CaorenCupChat.PrintToChatAll("继承遗志：" + string.Join("、", changes));
            return !excludeTarget || changes.Count != 0;
        }, channel: id);
    }

    private bool DeathSupplies(CCSPlayerController victim, bool useLiveInventory = false)
    {
        var pawn = victim.PlayerPawn.Value;
        if (pawn?.AbsOrigin is not { } origin) return false;
        var id = Id(victim);
        var applied = _match.Level(id, "legacy_double") > 0 && DropLegacySupplies(id, pawn, origin, useLiveInventory);
        if (!useLiveInventory) ApplyReferenceDeathBlast(victim, origin);
        return applied;
    }

    private bool DropLegacySupplies(string id, CCSPlayerPawn pawn, Vector origin, bool useLiveInventory)
    {
        var inventory = (useLiveInventory ? null : _deathInventory.GetValueOrDefault(pawn.EntityHandle.Raw))
            ?? CaorenCupGrenadeSupply.Inventory(pawn);
        var legacy = CaorenCupGrenadeSupply.Types.Take(3).SelectMany(weapon => Enumerable.Repeat(weapon,
            inventory.GetValueOrDefault(weapon))).Take(2).ToArray();
        return legacy.Length > 0 && Effect(id, "legacy_double", 1, 0, () =>
        {
            var dropped = false;
            foreach (var weapon in legacy)
                dropped |= TryDropLegacyGrenade(weapon, origin);
            return dropped;
        });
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
