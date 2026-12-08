using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Gamemodes.Infection;

internal sealed partial class InfectionEquipmentCss
{
    private sealed record Parked(uint Weapon, bool Pickable, int Clip1, int Clip2, int[] Reserve);

    // The native ledger outlives the policy round, including a grant that never reached Policy.
    private sealed class Loan(InfectionEquipmentCss host, InfectionSpawn spawn, ushort[] beforePool, InfectionLoanLife life) : IInfectionEquipmentLoan
    {
        internal InfectionSpawn Spawn => spawn;
        internal int Slot => life.Slot;
        public uint Weapon { get; set; }
        public bool PendingReturn { get; private set; }
        internal Parked? Original;
        internal bool GrantUnconfirmed;
        internal InfectionEquipmentAkRetirement Retirement { get; } = new();
        private bool _done, _discardIssued, _returnObserved, _tracedBoundary;
        private double? _pendingSince;
        private bool _warned;
        internal Dictionary<int, ushort> ZeroedPool { get; } = [];
        internal void RememberPool(int index) => ZeroedPool.TryAdd(index, beforePool[index]);

        public void Close(bool restorePrimary)
        {
            if (_done) return;
            if (!restorePrimary) life.Invalidate("policy_exit");
            PendingReturn = true;
        }

        internal void Invalidate(string boundary)
        {
            life.Invalidate(boundary);
            Close(false);
        }

        private bool Tracked => !host._endedMap && !_done &&
            ReferenceEquals(host._loans.GetValueOrDefault(spawn.Player), this);

        internal bool Park(uint raw, Func<bool> canOpen)
        {
            if (ExactParkTarget() is null) return false;
            host.BeforeReloadWeaponPark?.Invoke(spawn.Player, raw);
            if (ExactParkTarget() is not { } fresh) return false;
            var gun = fresh.Gun;
            Original = new(raw, gun.CanBePickedUp, gun.Clip1, gun.Clip2, gun.ReserveAmmo.ToArray());
            host.TraceLoan(this, "LOAN_BEFORE", raw,
                $" clip={gun.Clip1}/{gun.Clip2} reserve={gun.ReserveAmmo[0]}/{gun.ReserveAmmo[1]}{Sidearm(fresh.Pawn)}");
            if (ExactParkTarget() is null) return false;
            if (host._transfer!.TryPark(spawn.Pawn, raw, host.NativeLoanWindow, () => ExactLife() is not null))
            {
                host.TraceLoan(this, "LOAN_PARK", raw);
                return ExactLife() is not null;
            }
            // Only a still-valid opening can use TryPark(false) as a no-mutation receipt.
            if (ExactLife() is not null) Original = null;
            return false;

            CCSPlayerPawn? ExactLife() => canOpen() && Tracked && !PendingReturn ? ResolveNativeGuard(spawn)?.Pawn : null;
            (CCSPlayerPawn Pawn, CCSWeaponBase Gun)? ExactParkTarget() =>
                ExactLife() is { } pawn && pawn.WeaponServices is { PreventWeaponPickup: false } ws &&
                ws.ActiveWeapon.Raw == raw && ExactOwned(pawn, raw) is { } exact && IsPrimary(exact)
                    ? (pawn, exact) : null;
        }

        // Also used by CanUse outside the lexical pre-world frame. The existing hook guards
        // the world there. An event closes this permission even before entity fields change.
        internal bool AllowsAk(CCSPlayerPawn pawn, uint raw) => life.Restorable && Tracked &&
            Id(pawn) == spawn.Pawn && SameLife()?.Pawn is { } current &&
            ExactOwned(current, raw) is { DesignerName: "weapon_ak47" };

        internal bool AllowsReturn(CCSPlayerPawn pawn, uint raw) => PendingReturn && life.Restorable && Tracked && Weapon == 0 &&
            !GrantUnconfirmed && Original?.Weapon == raw && Gun(raw) is not null && Id(pawn) == spawn.Pawn &&
            SameLife() is not null && host._transfer!.AllowsWorldReturn(spawn.Pawn, raw);

        internal (CCSPlayerController Player, CCSPlayerPawn Pawn)? Restorable() => host.NativeLoanWindow() ? SameLife() : null;

        private (CCSPlayerController Player, CCSPlayerPawn Pawn)? SameLife()
        {
            if (!Tracked || !life.Restorable) return null;
            if (host.ResolveSettlement(spawn) is { } same) return same;
            Invalidate("native_life_changed");
            return null;
        }

        internal void Advance()
        {
            if (!PendingReturn || !host.NativeLoanWindow() || !Tracked || !life.Enter()) return;
            try
            {
                _ = Restorable();
                if (!life.Restorable && !DiscardOriginal()) return;
                if (GrantUnconfirmed) return; // No exact receipt: never assume that give did nothing.
                if (Weapon != 0)
                {
                    if (!host.RetireLoanAk(this)) return;
                    uint retired = Weapon;
                    host._issued.Remove(retired);
                    Weapon = 0;
                    host.TraceLoan(this, "LOAN_AK_RETIRED", retired);
                }
                if (!host.NativeLoanWindow()) return;
                if (Restorable() is not null && !ReturnOriginal()) return;
                if (!host.NativeLoanWindow()) return;
                if (!life.Restorable && !DiscardOriginal()) return;
                foreach (var (index, before) in ZeroedPool)
                {
                    if (!life.Restorable) break;
                    if (Restorable()?.Pawn.WeaponServices is not { } ws || (uint)index >= ws.Ammo.Length) return;
                    if (ws.Ammo[index] == 0) ws.Ammo[index] = before;
                }
                if (!host.NativeLoanWindow() || !Tracked || Original is not null) return;
                PendingReturn = false;
                _done = true;
                host._loans.Remove(spawn.Player);
            }
            finally { life.Exit(); }
        }

        internal void ReportPending()
        {
            if (!host.NativeLoanWindow()) return;
            if (!_tracedBoundary && life.Boundary is { } boundary)
            {
                _tracedBoundary = true;
                host.TraceLoan(this, "LOAN_LIFE_INVALIDATED", Weapon, $" cause={boundary}");
            }
            if (!PendingReturn || _warned) return;
            _pendingSince ??= Server.EngineTime;
            if (Server.EngineTime - _pendingSince.Value < 3) return;
            _warned = true;
            host.TraceLoan(this, "LOAN_SETTLEMENT_PENDING", Weapon, $" grantUnconfirmed={GrantUnconfirmed}");
        }

        private bool ReturnOriginal()
        {
            if (Original is not { } saved) return true;
            if (Restorable()?.Pawn is not { } pawn || Gun(saved.Weapon) is null) return false;
            if (!_returnObserved)
            {
                if (ExactOwned(pawn, saved.Weapon) is null)
                    host._transfer!.TryReequip(spawn.Pawn, saved.Weapon, host.NativeLoanWindow, () => Restorable() is not null);
                if (Attached() is null) return false;
                host._transfer!.Discard(spawn.Pawn, saved.Weapon); // Also releases a partial park that left it carried.
                _returnObserved = true;
            }
            if (Attached() is not { } gun) return false;
            SetClip(gun, saved.Clip1);
            if (Attached() is not { } clip2) return false;
            if (clip2.Clip2 != saved.Clip2)
            {
                clip2.Clip2 = saved.Clip2;
                Notify(clip2, "CBasePlayerWeapon", "m_iClip2");
            }
            if (Attached() is not { } reserve0) return false;
            SetReserve(reserve0, 0, saved.Reserve[0]);
            if (Attached() is not { } reserve1) return false;
            SetReserve(reserve1, 1, saved.Reserve[1]);
            if (Restorable()?.Pawn is not { } same || ExactOwned(same, saved.Weapon) is not { } returned ||
                returned.Clip1 != saved.Clip1 || returned.Clip2 != saved.Clip2 || !returned.ReserveAmmo.SequenceEqual(saved.Reserve)) return false;
            returned.CanBePickedUp = saved.Pickable;
            if (host._stats.TryGetValue(spawn, out var status)) status.PinRestoredReserve = saved.Weapon;
            host.TraceLoan(this, "LOAN_RETURN_DETAIL", saved.Weapon,
                $" owner=0x{spawn.Pawn:x8} clip={returned.Clip1}/{returned.Clip2} reserve={returned.ReserveAmmo[0]}/{returned.ReserveAmmo[1]}{Sidearm(same)} akLive=False akCarried=False");
            Original = null;
            return true;

            CCSWeaponBase? Attached() => Restorable()?.Pawn is { } current ? ExactOwned(current, saved.Weapon) : null;
        }

        private bool DiscardOriginal()
        {
            if (Original is not { } saved) return true;
            if (!host.NativeLoanWindow() || !Detached(saved.Weapon, out var gun)) return false;
            if (gun is not null)
            {
                gun.CanBePickedUp = false;
                if (!_discardIssued) { _discardIssued = true; gun.Remove(); }
                if (!host.NativeLoanWindow() || !Detached(saved.Weapon, out gun) || gun is not null) return false;
            }
            host._transfer!.Discard(spawn.Pawn, saved.Weapon);
            if (!_discardIssued) host.TraceLoan(this, "LOAN_ORIGINAL_GONE", saved.Weapon);
            host.TraceLoan(this, "LOAN_ORIGINAL_ABANDONED", saved.Weapon);
            Original = null;
            return true;
        }

        private bool Detached(uint raw, out CCSWeaponBase? gun)
        {
            gun = Gun(raw);
            var pawn = Pawn(spawn.Pawn);
            // Held after an invalidation is not a return receipt, even on the same raw.
            // A valid but unresolvable owner is also not proof of detach.
            return gun?.OwnerEntity.IsValid != true && (pawn is null ||
                pawn.WeaponServices is { } ws && !ws.MyWeapons.Any(h => h.Raw == raw));
        }
    }

    private static CCSWeaponBase? ExactOwned(CCSPlayerPawn pawn, uint raw) =>
        pawn.WeaponServices is { } ws && ws.MyWeapons.Count(h => h.Raw == raw) == 1 &&
        Gun(raw) is { } gun && gun.OwnerEntity.Raw == Id(pawn) &&
        gun.OwnerEntity.Value is { IsValid: true } owner && Id(owner) == Id(pawn) ? gun : null;

    // After the authoritative round closes, the old same life may still be in the world.
    // Do not add a WarmupPeriod gate: Core's single-stop settlement retains its native timing.
    private static (CCSPlayerController Player, CCSPlayerPawn Pawn)? ResolveNativeGuard(InfectionSpawn life) =>
        InfectionNative.Controller(life.Player) is { Connected: PlayerConnectedState.Connected, PawnIsAlive: true, Team: CsTeam.CounterTerrorist } player &&
        player.EntityHandle.Raw == life.Player && player.PlayerPawn.Raw == life.Pawn &&
        player.PlayerPawn.Value is { IsValid: true, LifeState: (byte)LifeState_t.LIFE_ALIVE, Health: > 0, TeamNum: (byte)CsTeam.CounterTerrorist } pawn &&
        pawn.Controller.Raw == life.Player && Id(pawn) == life.Pawn
            ? (player, pawn) : null;

    private (CCSPlayerController Player, CCSPlayerPawn Pawn)? ResolveSettlement(InfectionSpawn life) =>
        Policy.Active && !IsCurrent(life) ? null : ResolveNativeGuard(life);

    private bool RetireLoanAk(Loan loan)
    {
        uint raw = loan.Weapon;
        (CCSPlayerPawn Pawn, CCSWeaponBase Gun)? ExactHeld() =>
            loan.PendingReturn && loan.Weapon == raw && loan.Restorable()?.Pawn is
                { ItemServices: not null, WeaponServices: { PreventWeaponPickup: false } } pawn &&
            ExactOwned(pawn, raw) is { DesignerName: "weapon_ak47" } gun && IsPrimary(gun) ? (pawn, gun) : null;
        (CCSPlayerPawn Pawn, CCSWeaponBase Gun)? ExactActive() =>
            ExactHeld() is { } held && held.Pawn.WeaponServices?.ActiveWeapon.Raw == raw ? held : null;
        bool SelectExact() => ExactHeld() is { } held && held.Pawn.WeaponServices is { } ws &&
            SelectForLoan("retire", loan.Spawn, raw, ws.ActiveWeapon.Raw, () => ExactHeld().HasValue);
        InfectionEquipmentAkRetirement.State Read()
        {
            if (!NativeLoanWindow()) return new(true, false, false, false, false);
            var gun = Gun(raw);
            var pawn = Pawn(loan.Spawn.Pawn);
            var ws = pawn?.WeaponServices;
            return new(gun is not null, pawn is null || ws is not null, ws?.MyWeapons.Any(h => h.Raw == raw) == true,
                gun?.OwnerEntity.IsValid == true, ExactActive().HasValue);
        }
        void Drop()
        {
            if (ExactActive() is not { } held || held.Pawn.ItemServices is not { } items) return;
            held.Gun.CanBePickedUp = false;
            try { items.As<CCSPlayer_ItemServices>().DropActivePlayerWeapon(held.Gun); }
            finally
            {
                if (NativeLoanWindow() && Gun(raw) is { } dropped &&
                    (!dropped.OwnerEntity.IsValid || ExactHeld().HasValue)) dropped.CanBePickedUp = false;
            }
            TraceLoan(loan, "LOAN_AK_ACTIVE_DROP", raw, $" active=0x{raw:x8}");
        }
        void Remove()
        {
            if (Read() is not { Live: true, Detached: true } || Gun(raw) is not { } gun) return;
            gun.CanBePickedUp = false;
            gun.Remove();
        }
        return loan.Retirement.Advance(Read, Drop, Remove, ExactHeld().HasValue ? SelectExact : null);
    }

    private static string Sidearm(CCSPlayerPawn pawn) => " sidearm=" + string.Join(",", Weapons(pawn)
        .Where(w => w.VData?.GearSlot == gear_slot_t.GEAR_SLOT_PISTOL)
        .Select(w => $"0x{Id(w):x8}:{w.Clip1}/{w.Clip2}:{w.ReserveAmmo[0]}/{w.ReserveAmmo[1]}"));

    internal Action<string>? LoanTrace { get; init; }
    private void TraceLoan(Loan loan, string marker, uint raw, string detail = "") => LoanTrace?.Invoke(
        $"{marker} tick={Server.TickCount} pawn=0x{loan.Spawn.Pawn:x8} raw=0x{raw:x8} original=0x{loan.Original?.Weapon ?? 0:x8}{detail} player=0x{loan.Spawn.Player:x8}");

    internal bool LoansSettled => _loans.Count == 0 && _openingLoan.Count == 0;
    internal bool HasLoanTransactions => !LoansSettled;
    internal bool OwnsReloadTransferWeapon(uint raw) => raw != 0 &&
        _loans.Values.Any(loan => loan.Weapon == raw || loan.Original?.Weapon == raw);
    internal Action<uint, uint>? BeforeReloadWeaponPark { get; init; }
    internal void InvalidateLoan(uint player, string boundary)
    {
        _openingLoan.GetValueOrDefault(player)?.Invalidate(boundary);
        _loans.GetValueOrDefault(player)?.Invalidate(boundary);
    }
    internal void InvalidateLoanSlot(int slot)
    {
        // No slot lookup: a missing disconnect receipt can revoke a captured slot, not authorize a restore.
        foreach (var opening in _openingLoan.Values)
            if (opening.Slot == slot) opening.Invalidate("disconnect:slot");
        foreach (var loan in _loans.Values)
            if (loan.Slot == slot) loan.Invalidate("disconnect:slot");
    }
    internal void InvalidateAllLoans(string boundary)
    {
        foreach (var opening in _openingLoan.Values) opening.Invalidate(boundary);
        foreach (var loan in _loans.Values) loan.Invalidate(boundary);
    }
    internal void ForgetEndedMap()
    {
        _endedMap = true;
        InvalidateAllLoans("map_end");
        _openingLoan.Clear();
        _loans.Clear();
        _issued.Clear();
        _fire.Clear();
        // The old adapter is discarded by OnStopped; do not resolve handles from this map.
    }

    internal void PulseLoanSettlement()
    {
        if (!NativeLoanWindow() || !_loans.Values.Any(loan => loan.PendingReturn)) return;
        // The engine destroys its rules before OnMapEnd; old weapon-service vectors are unsafe in that gap.
        if (InfectionNative.TryRules() is null) return;
        foreach (var loan in _loans.Values.ToArray())
        {
            loan.Advance();
            loan.ReportPending();
        }
    }
}
