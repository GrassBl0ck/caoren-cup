using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Entities.Constants;
using CounterStrikeSharp.API.Modules.Memory.DynamicFunctions;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Gamemodes.Infection;

// Only an exact native detach and the observed return of the same handle may succeed.
internal interface IInfectionEquipmentWeaponTransfer
{
    bool TryPark(uint pawn, uint weapon, Func<bool> inWorld, Func<bool> sameLife);
    bool TryReequip(uint pawn, uint weapon, Func<bool> inWorld, Func<bool> sameLife);
    bool AllowsWorldReturn(uint pawn, uint weapon);
    void Discard(uint pawn, uint weapon);
}

internal sealed partial class InfectionEquipmentCss : IInfectionEquipmentHost
{
    private sealed class Override<T>(Func<T> read, Action<T> write) where T : IEquatable<T>
    {
        private T? _before, _applied;
        private bool _changed;
        internal void Set(T value)
        {
            var current = read();
            if (current.Equals(value)) return;
            if (!_changed) _before = current;
            _changed = true;
            _applied = value;
            write(value);
        }
        internal void Release()
        {
            if (_changed && read().Equals(_applied)) write(_before!);
            _changed = false;
        }
    }

    private sealed class Stats
    {
        internal Override<int>? Money, Armor, Health;
        internal Override<bool>? PreventPickup;
        internal nint MoneyServices, PickupServices;
        internal uint? PinRestoredReserve;
    }

    private readonly IInfectionLoadout _baseLoadout;
    private readonly Func<uint, InfectionSide> _side;
    private readonly IInfectionEquipmentWeaponTransfer? _transfer;
    private readonly bool _exactFireLink;
    private readonly bool _nativeMolotovDamageConfigured;
    private readonly bool _nativeBuy;
    private readonly Dictionary<InfectionSpawn, Stats> _stats = [];
    private readonly Dictionary<uint, Loan> _loans = [];
    private readonly Dictionary<uint, (InfectionSpawn Life, int? ClipCeiling)> _issued = [];
    private readonly InfectionEquipmentFire _fire = new();
    private (uint Pawn, string Name, Func<bool>? Allowed)? _grant;
    private int _bank;
    private bool _endedMap;
    internal InfectionEquipment Policy { get; }
    internal Func<InfectionSpawn, bool>? IsLive { get; init; }
    internal Func<bool>? RoundAccepting { get; init; }
    // Consumed by the future native next-shot bridge; this adapter does not fake it with animation rate.
    internal Func<InfectionSpawn, float>? ReloadDurationFactor { get; init; }

    internal InfectionEquipmentCss(IInfectionLoadout baseLoadout, Func<uint, InfectionSide> side,
        Func<InfectionSpawn, InfectionPurification> purifyNearby, bool nativeBuy = false,
        IInfectionEquipmentWeaponTransfer? transfer = null, bool exactFireLink = false,
        Func<int, int, int>? next = null, bool nativeMolotovDamageConfigured = false)
    {
        (_baseLoadout, _side, _nativeBuy, _transfer) = (baseLoadout, side, nativeBuy, transfer);
        _nativeMolotovDamageConfigured = nativeMolotovDamageConfigured;
        // Native damage already accounts for the reduction; never stack the legacy scaler.
        _exactFireLink = exactFireLink && !nativeMolotovDamageConfigured;
        Policy = new(this, next ?? Random.Shared.Next, purifyNearby);
    }

    internal void Open(InfectionRoundState round)
    {
        if (!LoansSettled) throw new InvalidOperationException("上一回合的装备尚待原生确认。");
        VerifyAmmoMode();
        if (_nativeBuy && (InfectionNative.BindCvar("mp_buy_anywhere").Read() != 3 ||
                           InfectionNative.BindCvar("mp_buytime").Read() < InfectionRound.DurationSeconds + 10))
            throw new InvalidOperationException("原生购买设置尚未由生化模式事务接管。");
        _bank = ConVar<int>.Find("mp_maxmoney")?.Value ?? 0;
        if (_bank <= 0) throw new InvalidOperationException("服务器没有可用的原生经济上限。");
        Policy.Open(round);
    }

    // Never toggle or restore sv_infinite_ammo. A conflicting outside owner prevents play,
    // rather than allowing that setting to refill a T pistol or the loan AK.
    internal static bool AmmoModeAllowed(int? value, string? waitingModeId) =>
        value == 0 || (waitingModeId == "deathmatch" && value == 2);

    internal static void VerifyAmmoMode(string? waitingModeId = null)
    {
        if (!AmmoModeAllowed(ConVar<int>.Find("sv_infinite_ammo")?.Value, waitingModeId))
            throw new InvalidOperationException("限弹装备要求服务器原有 sv_infinite_ammo 为 0。");
    }

    internal void Pulse()
    {
        if (!Policy.Active) return;
        VerifyAmmoMode();
        Policy.Pulse();
    }

    internal void Close(bool mapEnding = false)
    {
        if (_endedMap) return;
        var failures = new List<Exception>();
        void Try(Action action) { try { action(); } catch (Exception ex) { failures.Add(ex); } }
        Try(() => Policy.Close(mapEnding));
        // A grant can fail before Policy gets a loan. Keep every exact AK out of generic Destroy.
        foreach (var loan in _loans.Values) loan.Close(!mapEnding);
        foreach (var id in _issued.Keys.ToArray())
            if (!_loans.Values.Any(loan => loan.Weapon == id)) Try(() => Destroy(id));
        foreach (var id in _fire.LiveSources()) Try(() =>
        {
            if (new CHandle<CBaseEntity>(id).Value is { IsValid: true } entity &&
                entity.DesignerName is "inferno" or "molotov_projectile") entity.Remove();
            _fire.Forget(id);
        });
        if (failures.Count > 0) throw new AggregateException("原生装备清理未完成。", failures);
        _fire.Clear();
    }

    private static CCSPlayerPawn? Pawn(uint id) => new CHandle<CCSPlayerPawn>(id).Value is { IsValid: true } p && Id(p) == id ? p : null;
    private static CCSWeaponBase? Gun(uint id) => new CHandle<CCSWeaponBase>(id).Value is { IsValid: true } w && Id(w) == id ? w : null;
    private static bool Matches(InfectionSide side, CsTeam team) => side switch
    {
        InfectionSide.Guard => team == CsTeam.CounterTerrorist,
        InfectionSide.Infected => team == CsTeam.Terrorist,
        _ => false,
    };
    private (CCSPlayerController Player, CCSPlayerPawn Pawn)? Resolve(InfectionSpawn life) =>
        IsLive?.Invoke(life) != false && _side(life.Player) == life.Side && InfectionNative.Controller(life.Player) is { PawnIsAlive: true } p &&
        Matches(life.Side, p.Team) && p.PlayerPawn.Value is { IsValid: true, Health: > 0 } pawn &&
        pawn.EntityHandle.Raw == life.Pawn ? (p, pawn) : null;
    private static uint Id(CEntityInstance entity) => entity.EntityHandle.Raw;
    private static bool Carries(CCSPlayerPawn pawn, uint id) => pawn.WeaponServices?.MyWeapons.Any(h => h.Raw == id) == true;
    private static CCSWeaponBase[] Weapons(CCSPlayerPawn pawn) => pawn.WeaponServices?.MyWeapons.Select(h => h.Value)
        .Where(w => w is { IsValid: true }).Select(w => w!.As<CCSWeaponBase>()).ToArray() ?? [];
    private static bool IsPrimary(CCSWeaponBase w) => w.VData?.GearSlot == gear_slot_t.GEAR_SLOT_RIFLE;
    private static CCSWeaponBase? ActiveWeapon(CCSPlayerPawn pawn) => pawn.WeaponServices?.ActiveWeapon.Value is
        { IsValid: true } weapon && Carries(pawn, Id(weapon)) ? weapon.As<CCSWeaponBase>() : null;
    private static bool IsFirearm(CCSWeaponBaseVData? v) => v is { MaxClip1: > 0 } &&
        v.GearSlot is gear_slot_t.GEAR_SLOT_RIFLE or gear_slot_t.GEAR_SLOT_PISTOL;

    public bool IsCurrent(InfectionSpawn life) => Resolve(life).HasValue;
    public bool Owns(InfectionSpawn life, uint weapon) => Resolve(life) is { } live && Carries(live.Pawn, weapon);
    public int Clip(uint weapon) => Gun(weapon)?.Clip1 ?? -1;

    private T WithGrant<T>(uint pawn, string name, Func<T> give, Func<bool>? allowed = null)
    {
        var prior = _grant;
        _grant = (pawn, name, allowed);
        try { return give(); }
        finally { _grant = prior; }
    }

    public uint? EquipBase(InfectionSpawn life)
    {
        _stats.Add(life, new());
        return WithGrant(life.Pawn, life.Side == InfectionSide.Guard ? "weapon_m4a1" : "weapon_knife", () =>
        {
            _baseLoadout.Equip(life);
            if (life.Side != InfectionSide.Infected || Resolve(life) is not { } live) return (uint?)null;
            return Id(Weapons(live.Pawn).Single(w => w.DesignerName.Contains("knife", StringComparison.Ordinal)));
        });
    }

    public uint? Give(InfectionSpawn life, InfectionEquipmentItem item, int clip)
    {
        // The exact AK can only be issued inside its registered opening transaction.
        if (item == InfectionEquipmentItem.LoanAk || Resolve(life) is not { } live ||
            (item == InfectionEquipmentItem.Molotov && !_exactFireLink && !_nativeMolotovDamageConfigured)) return null;
        if (item != InfectionEquipmentItem.Molotov &&
            Weapons(live.Pawn).Any(w => w.VData?.GearSlot == gear_slot_t.GEAR_SLOT_PISTOL)) return null;
        string name = item switch
        {
            InfectionEquipmentItem.Glock => "weapon_glock", InfectionEquipmentItem.Usp => "weapon_usp_silencer",
            InfectionEquipmentItem.Molotov => "weapon_molotov", InfectionEquipmentItem.Deagle => "weapon_deagle",
            _ => throw new ArgumentOutOfRangeException(nameof(item)),
        };
        var services = live.Pawn.WeaponServices;
        bool pickupBlocked = services?.PreventWeaponPickup == true;
        if (pickupBlocked) services!.PreventWeaponPickup = false;
        CCSWeaponBase? gun;
        try { gun = WithGrant(life.Pawn, name, () => live.Player.GiveNamedItem<CCSWeaponBase>(name)); }
        finally { if (pickupBlocked) services!.PreventWeaponPickup = true; }
        if (gun is not { IsValid: true }) return null;
        uint id = Id(gun);
        _issued.Add(id, (life, item == InfectionEquipmentItem.Molotov ? null : clip));
        gun.CanBePickedUp = false;
        if (!Carries(live.Pawn, id))
        {
            Destroy(id);
            return null;
        }
        if (item != InfectionEquipmentItem.Molotov)
        {
            SetClip(gun, clip);
            Limit(live.Pawn, gun, null);
        }
        else if (_exactFireLink) _fire.Grant(id, life.Pawn);
        return id;
    }

    public void Destroy(uint weapon)
    {
        if (_loans.Values.Any(loan => loan.Weapon == weapon))
            throw new InvalidOperationException("临时 AK 必须由原生移离事务清理。");
        if (Gun(weapon) is { } gun)
        {
            // Detach through the SDK, not by editing weapon vectors/OwnerEntity. On death the
            // owner can already be null; the full-serial handle still selects our own entity.
            if (gun.OwnerEntity.Value is { IsValid: true, DesignerName: "player" } owner &&
                owner.As<CCSPlayerPawn>() is { } pawn && Carries(pawn, weapon)) pawn.RemovePlayerItem(gun);
            if (gun.IsValid) gun.Remove();
        }
        _issued.Remove(weapon);
        _fire.Forget(weapon);
    }

    internal InfectionRifleSelector? RifleSelector { get; init; }
    internal Func<bool>? InNativeLoanFrame { get; init; }
    internal Func<InfectionRoundId?>? AcceptingLoanRound { get; init; }
    private bool NativeLoanWindow() => !_endedMap && InNativeLoanFrame?.Invoke() == true;
    private readonly Dictionary<uint, InfectionLoanLife> _openingLoan = [];

    public IInfectionEquipmentLoan? LoanAk(InfectionSpawn life)
    {
        if (!NativeLoanWindow() || AcceptingLoanRound?.Invoke() is not { } round ||
            life.Side != InfectionSide.Guard || _loans.ContainsKey(life.Player) || ResolveNativeGuard(life) is not { } initial) return null;
        var generation = new InfectionLoanLife(initial.Player.Slot);
        if (!_openingLoan.TryAdd(life.Player, generation)) return null;
        generation.Enter();
        try
        {
            bool CanOpen()
            {
                if (!generation.Restorable || !NativeLoanWindow() || !ReferenceEquals(AcceptingLoanRound?.Invoke(), round)) return false;
                if (Policy.CurrentLife(life.Player) == life && ResolveNativeGuard(life) is not null) return generation.Restorable;
                InvalidateLoan(life.Player, "native_life_changed");
                return false;
            }
            if (!CanOpen() || ResolveNativeGuard(life)?.Pawn is not { } pawn ||
                pawn.WeaponServices is not { PreventWeaponPickup: false } ws ||
                ws.MyWeapons.Any(h => h.Value is not { IsValid: true } w || Id(w) != h.Raw)) return null;
            var guns = Weapons(pawn).Where(IsPrimary).ToArray();
            if (guns.Length > 1 || (guns.Length == 1 && _transfer is null)) return null;
            uint? original = guns.Length == 1 ? Id(guns[0]) : null;
            uint previous = ws.ActiveWeapon.Raw;
            if (original is uint gunRaw && previous != gunRaw &&
                !SelectForLoan("park", life, gunRaw, previous, CanOpen)) return null;

            if (!CanOpen() || ResolveNativeGuard(life)?.Pawn is not { } current ||
                current.WeaponServices is not { PreventWeaponPickup: false } services) return null;
            var loan = new Loan(this, life, services.Ammo.ToArray(), generation);
            _loans.Add(life.Player, loan); // After selection: CanUse must not see this rifle as a competing pickup.
            bool granted = false;
            try
            {
                if (original is uint raw && !loan.Park(raw, CanOpen)) return null;
                bool MayGive() => CanOpen() && !loan.PendingReturn;
                if (!GiveLoan(loan, MayGive)) return null;
                TraceLoan(loan, "LOAN_AK", loan.Weapon);
                granted = MayGive() && ResolveNativeGuard(life)?.Pawn is { } same && ExactOwned(same, loan.Weapon) is not null;
                return granted ? loan : null;
            }
            finally
            {
                if (!granted) loan.Close(true); // Monotone: cannot undo a reentrant invalidation.
            }
        }
        finally
        {
            _openingLoan.Remove(life.Player);
            generation.Exit();
        }
    }

    private bool GiveLoan(Loan loan, Func<bool> mayGive)
    {
        const string name = "weapon_ak47";
        const int clip = 30;
        var life = loan.Spawn;
        if (!mayGive() || ResolveNativeGuard(life) is not { } before ||
            before.Pawn.WeaponServices is not { PreventWeaponPickup: false } ws ||
            ws.MyWeapons.Any(h => h.Value is not { IsValid: true } w || Id(w) != h.Raw) ||
            Weapons(before.Pawn).Any(IsPrimary)) return false;
        loan.GrantUnconfirmed = true;
        var result = WithGrant(life.Pawn, name, () => before.Player.GiveNamedItem<CCSWeaponBase>(name), mayGive);
        // Register the exact receipt before checking the life again: even a late AK is a debt.
        if (!NativeLoanWindow() || result is not { IsValid: true, DesignerName: name }) return false;
        uint raw = Id(result);
        if (raw == 0 || Gun(raw) is not { DesignerName: name } || !_issued.TryAdd(raw, (life, clip))) return false;
        loan.Weapon = raw;
        loan.GrantUnconfirmed = false;
        if (Current() is not { } first) return false;
        first.Gun.CanBePickedUp = false;
        SetClip(first.Gun, clip);
        if (Current() is not { } now) return false;
        Limit(now.Pawn, now.Gun, loan, mayGive);
        return Current() is not null;

        (CCSPlayerPawn Pawn, CCSWeaponBase Gun)? Current() => mayGive() && ResolveNativeGuard(life)?.Pawn is
            { WeaponServices: { PreventWeaponPickup: false } } pawn &&
            ExactOwned(pawn, loan.Weapon) is { DesignerName: name } gun && IsPrimary(gun) ? (pawn, gun) : null;
    }

    private bool SelectForLoan(string step, InfectionSpawn life, uint raw, uint previous, Func<bool> allowed)
    {
        bool exact = RifleSelector?.TrySelect(life.Pawn, raw, previous, allowed) == true;
        LoanTrace?.Invoke($"LOAN_SELECT step={step} tick={Server.TickCount} player=0x{life.Player:x8} " +
            $"pawn=0x{life.Pawn:x8} before=0x{previous:x8} target=0x{raw:x8} exact={exact}");
        return exact;
    }

    private static void Notify(CBaseEntity entity, string type, string field) => Utilities.SetStateChanged(entity, type, field);
    private static void SetClip(CCSWeaponBase weapon, int value)
    {
        if (weapon.Clip1 == value) return;
        weapon.Clip1 = value;
        Notify(weapon, "CBasePlayerWeapon", "m_iClip1");
    }
    private static void SetReserve(CCSWeaponBase weapon, int index, int value)
    {
        if (weapon.ReserveAmmo[index] == value) return;
        weapon.ReserveAmmo[index] = value;
        Notify(weapon, "CBasePlayerWeapon", "m_pReserveAmmo");
    }

    private void Limit(CCSPlayerPawn pawn, CCSWeaponBase gun, Loan? loan, Func<bool>? allowed = null)
    {
        uint id = Id(gun);
        if (!_issued.TryGetValue(id, out var issue) || issue.ClipCeiling is not int remaining) return;
        var exactLoan = loan?.Weapon == id ? loan : null;
        if (!RefreshLoan()) return;
        SetReserve(gun, 0, 0);
        if (!RefreshLoan()) return;
        SetReserve(gun, 1, 0);
        if (!RefreshLoan()) return;
        if (gun.VData is { } v && pawn.WeaponServices is { } services)
        {
            void Zero(int index)
            {
                if ((uint)index >= services.Ammo.Length) return;
                exactLoan?.RememberPool(index);
                services.Ammo[index] = 0;
            }
            Zero(v.PrimaryAmmoType);
            if (v.MaxClip2 > 0) Zero(v.SecondaryAmmoType);
        }
        if (gun.Clip1 > remaining) SetClip(gun, remaining);
        else if (gun.Clip1 < remaining) _issued[id] = (issue.Life, Math.Max(gun.Clip1, 0));

        bool RefreshLoan()
        {
            if (exactLoan is null) return true;
            if (_endedMap || exactLoan.PendingReturn || allowed?.Invoke() == false ||
                ResolveNativeGuard(exactLoan.Spawn)?.Pawn is not { } same || !exactLoan.AllowsAk(same, id) ||
                ExactOwned(same, id) is not { } fresh) return false;
            (pawn, gun) = (same, fresh);
            return true;
        }
    }

    public void Maintain(InfectionSpawn life, uint? loan, uint? limitedPistol)
    {
        if (Resolve(life) is not { } live || !_stats.TryGetValue(life, out var stats)) return;
        var (player, pawn) = live;
        if (life.Side == InfectionSide.Infected)
        {
            if (pawn.WeaponServices is { } services)
            {
                if (stats.PickupServices != services.Handle)
                {
                    stats.PickupServices = services.Handle;
                    stats.PreventPickup = new(() => services.PreventWeaponPickup, b => services.PreventWeaponPickup = b);
                }
                stats.PreventPickup!.Set(true);
            }
            if (limitedPistol is uint id && Gun(id) is { } pistol && Carries(pawn, id)) Limit(pawn, pistol, null);
            return;
        }
        if (player.InGameMoneyServices is { } money)
        {
            if (stats.MoneyServices != money.Handle)
            {
                stats.MoneyServices = money.Handle;
                stats.Money = new(() => money.Account, value =>
                {
                    money.Account = value;
                    Notify(player, "CCSPlayerController", "m_pInGameMoneyServices");
                });
            }
            // Do not reduce an account another component has intentionally set above mp_maxmoney.
            if (money.Account < _bank) stats.Money!.Set(_bank);
        }
        stats.Armor ??= new(() => pawn.ArmorValue, value =>
        {
            pawn.ArmorValue = value;
            Notify(pawn, "CCSPlayerPawn", "m_ArmorValue");
        });
        if (pawn.ArmorValue < 100) stats.Armor.Set(100);
        foreach (var weapon in Weapons(pawn))
        {
            uint id = Id(weapon);
            if (loan == id) { Limit(pawn, weapon, _loans[life.Player]); continue; }
            if (_issued.ContainsKey(id) || _loans.GetValueOrDefault(life.Player)?.Original?.Weapon == id || stats.PinRestoredReserve == id || weapon.VData is not { } v || !IsFirearm(v)) continue;
            if (v.PrimaryReserveAmmoMax > weapon.ReserveAmmo[0]) SetReserve(weapon, 0, v.PrimaryReserveAmmoMax);
            if (v.MaxClip2 > 0 && v.SecondaryReserveAmmoMax > weapon.ReserveAmmo[1])
                SetReserve(weapon, 1, v.SecondaryReserveAmmoMax);
        }
    }

    // A freshly returned, unchanged gun keeps its exact reserve until used again.
    internal void UsedWeapon(CCSPlayerController? player)
    {
        if (!InfectionNative.IsHuman(player) || Policy.CurrentLife(Id(player!)) is not { } life ||
            Resolve(life) is not { } live || ActiveWeapon(live.Pawn) is not { } gun) return;
        uint handle = Id(gun);
        if (_stats[life].PinRestoredReserve == handle) _stats[life].PinRestoredReserve = null;
        if (_issued.ContainsKey(handle)) Limit(live.Pawn, gun, _loans.GetValueOrDefault(life.Player));
    }

    public void Heal(InfectionSpawn life, int amount)
    {
        if (Resolve(life) is not { } live) return;
        var pawn = live.Pawn;
        var stats = _stats[life];
        stats.Health ??= new(() => pawn.Health, v => { pawn.Health = v; Notify(pawn, "CBaseEntity", "m_iHealth"); });
        stats.Health.Set(InfectionEquipmentRules.AddHealth(pawn.Health, amount));
    }

    public uint? ActiveWeapon(InfectionSpawn life) => Resolve(life) is { } live &&
        ActiveWeapon(live.Pawn) is { } weapon ? Id(weapon) : null;

    public void RefillClip(InfectionSpawn life, uint id)
    {
        if (Resolve(life) is not { } live || ActiveWeapon(live.Pawn) is not { } weapon || Id(weapon) != id ||
            (_issued.ContainsKey(id) || _loans.GetValueOrDefault(life.Player)?.Original?.Weapon == id) ||
            weapon.VData is not { } v || !IsFirearm(v)) return;
        if (weapon.Clip1 < v.MaxClip1) SetClip(weapon, v.MaxClip1);
    }

    public void Leave(InfectionSpawn life, bool mapEnding)
    {
        if (!_stats.TryGetValue(life, out var stats)) return;
        if (!mapEnding)
        {
            if (InfectionNative.Controller(life.Player) is { } player && player.PlayerPawn.Value is { IsValid: true } pawn &&
                Id(pawn) == life.Pawn)
            {
                if (player.InGameMoneyServices?.Handle == stats.MoneyServices) stats.Money?.Release();
                if (player.PawnIsAlive && pawn.Health > 0) { stats.Armor?.Release(); stats.Health?.Release(); }
            }
            if (Pawn(life.Pawn)?.WeaponServices?.Handle == stats.PickupServices) stats.PreventPickup?.Release();
        }
        _stats.Remove(life);
    }

    internal bool MayPurchase(CCSPlayerController? player) => _nativeBuy && RoundAccepting?.Invoke() != false && InfectionNative.IsHuman(player) &&
        Policy.CurrentLife(Id(player!)) is { Side: InfectionSide.Guard };

    internal HookResult Drop(CCSPlayerController? player)
    {
        if (!InfectionNative.IsHuman(player) || player!.PlayerPawn.Value is not { IsValid: true } pawn ||
            ActiveWeapon(pawn) is not { } active) return HookResult.Continue;
        return Policy.DropLoan(Id(player), Id(active)) ? HookResult.Handled : HookResult.Continue;
    }

    internal HookResult CanAcquire(DynamicHook hook, bool blockBuying)
    {
        if (_endedMap || !Policy.Active && !blockBuying) return HookResult.Continue;
        var method = hook.GetParam<AcquireMethod>(2);
        var services = hook.GetParam<CCSPlayer_ItemServices>(0);
        var pawn = services.Pawn.Value;
        var player = pawn is { IsValid: true } ? pawn.Controller.Value?.As<CCSPlayerController>() : null;
        if (method != AcquireMethod.PickUp)
        {
            if (!MayPurchase(player)) return DenyPurchase(hook);
            // CanAcquire only gets an econ definition, not an entity handle. Do not use it
            // to authorize a world return; keep competitive acquisitions out of the reserved slot.
            if (pawn is { IsValid: true } && _loans.TryGetValue(Id(player!), out var loan) && loan.Spawn.Pawn == Id(pawn) &&
                IsPrimaryPurchase((ItemDefinition)hook.GetParam<CEconItemView>(1).ItemDefinitionIndex))
                return DenyPurchase(hook);
            return HookResult.Continue;
        }
        if (!Policy.Active || pawn is not { IsValid: true } ||
            (_grant is { } g && g.Pawn == Id(pawn) && g.Allowed?.Invoke() != false) ||
            (pawn.TeamNum != (byte)CsTeam.Terrorist && (!InfectionNative.IsHuman(player) || _side(Id(player!)) != InfectionSide.Infected)))
            return HookResult.Continue;
        hook.SetReturn(AcquireResult.NotAllowedByMode);
        return HookResult.Stop;
    }

    private static bool IsPrimaryPurchase(ItemDefinition item) => item is
        ItemDefinition.AK_47 or ItemDefinition.AUG or ItemDefinition.AWP or ItemDefinition.FAMAS or
        ItemDefinition.G3SG1 or ItemDefinition.GALIL_AR or ItemDefinition.M249 or ItemDefinition.M4A4 or
        ItemDefinition.MAC_10 or ItemDefinition.P90 or ItemDefinition.MP5_SD or ItemDefinition.UMP_45 or
        ItemDefinition.XM1014 or ItemDefinition.PP_BIZON or ItemDefinition.MAG_7 or ItemDefinition.NEGEV or
        ItemDefinition.SAWED_OFF or ItemDefinition.MP7 or ItemDefinition.MP9 or ItemDefinition.NOVA or
        ItemDefinition.RIOT_SHIELD or ItemDefinition.SCAR_20 or ItemDefinition.SG_553 or ItemDefinition.SSG_08 or ItemDefinition.M4A1_S;

    internal static HookResult DenyPurchase(DynamicHook hook)
    {
        hook.SetReturn(AcquireResult.NotAllowedForPurchase);
        return HookResult.Stop;
    }

    internal HookResult CanUse(DynamicHook hook)
    {
        if (_endedMap || !Policy.Active && _issued.Count == 0 && _loans.Count == 0) return HookResult.Continue;
        var services = hook.GetParam<CCSPlayer_WeaponServices>(0);
        var weapon = hook.GetParam<CBasePlayerWeapon>(1);
        if (weapon is not { IsValid: true }) return HookResult.Continue;
        uint handle = Id(weapon);
        var pawn = services.Pawn.Value is { IsValid: true } rawPawn ? rawPawn.As<CCSPlayerPawn>() : null;
        // Exact escrow gates precede the name-scoped exception; an unknown claimant cannot use either item.
        if (_loans.Values.FirstOrDefault(l => l.Original?.Weapon == handle) is { } escrow)
            return ExactDecision(pawn is not null && escrow.AllowsReturn(pawn, handle));
        if (_loans.Values.FirstOrDefault(l => l.Weapon == handle) is { } temporary)
            return ExactDecision(pawn is not null && temporary.AllowsAk(pawn, handle));
        if (pawn is null) return ExactDecision(_grant is not { Allowed: not null } grant || grant.Name != weapon.DesignerName);
        var player = pawn.Controller.Value?.As<CCSPlayerController>();
        uint? id = InfectionNative.IsHuman(player) ? Id(player!) : null;
        if (_grant is { } g && g.Name == weapon.DesignerName)
        {
            if (g.Pawn == Id(pawn)) return ExactDecision(g.Allowed?.Invoke() != false);
            if (g.Allowed is not null) return ExactDecision(false);
        }
        bool deny;
        if (_issued.TryGetValue(handle, out var item))
            deny = id != item.Life.Player || !Owns(item.Life, handle);
        else if (Policy.Active && (pawn.TeamNum == (byte)CsTeam.Terrorist || id is uint t && _side(t) == InfectionSide.Infected))
            deny = id is not uint infected || !Carries(pawn, handle) || !Policy.AllowsInfectedWeapon(infected, handle);
        else deny = id is uint ct && _loans.TryGetValue(ct, out var loan) &&
                    loan.Spawn.Pawn == Id(pawn) && IsPrimary(weapon.As<CCSWeaponBase>());
        return ExactDecision(!deny);

        HookResult ExactDecision(bool allow)
        {
            if (allow) return HookResult.Continue;
            hook.SetReturn(false);
            return HookResult.Stop;
        }
    }

    // These entry points require exact, engine-proven parentage, never time/position correlation.
    internal bool BindProjectile(uint issuedItem, CMolotovProjectile projectile) => Policy.Active &&
        _exactFireLink && projectile is { IsValid: true, DesignerName: "molotov_projectile", IsIncGrenade: false } &&
        _fire.Projectile(issuedItem, Id(projectile), projectile.OriginalThrower.Raw);
    internal bool BindInferno(uint projectile, CInferno inferno) => Policy.Active && _exactFireLink &&
        inferno is { IsValid: true, DesignerName: "inferno" } && _fire.Inferno(projectile, Id(inferno));
    internal void Deleted(CEntityInstance entity) { if (entity.IsValid) _fire.Forget(Id(entity)); }
    internal void Damage(CTakeDamageInfo info)
    {
        if (_exactFireLink && Policy.Active && (info.BitsDamageType & DamageTypes_t.DMG_BURN) != 0 && _fire.IsSource(info.Inflictor.Raw))
            info.Damage = InfectionEquipmentFire.Scale(info.Damage);
    }
}
