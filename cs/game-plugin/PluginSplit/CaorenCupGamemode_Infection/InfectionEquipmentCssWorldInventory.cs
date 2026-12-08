using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Gamemodes.Infection;

// R54: exact active native drop and ordinary world touch. Requires the live CanUse pre-hook.
internal sealed class InfectionEquipmentCssWorldInventory : IInfectionEquipmentNativeInventory
{
    private sealed class Entry(uint pawn, CCSWeaponBase gun)
    {
        public readonly uint Pawn = pawn;
        public readonly bool Removeable = gun.Removeable, Use = gun.RequireUseToTouch, Pickable = gun.CanBePickedUp;
        public bool Parked, Returning;
        public int? Placed;
    }

    private readonly Dictionary<uint, Entry> _items = [];
    public bool WorldReturn => true;
    private static uint Id(CEntityInstance entity) => entity.EntityHandle.Raw;
    public bool Reserve(CCSPlayerPawn pawn, CCSWeaponBase weapon) =>
        pawn.WeaponServices?.ActiveWeapon.Raw == Id(weapon) && pawn.ItemServices is not null &&
        pawn.AbsOrigin is not null && _items.TryAdd(Id(weapon), new(Id(pawn), weapon));

    public bool Park(CCSPlayerPawn pawn, CCSWeaponBase weapon, Func<bool> dropIfActive, Func<bool> inWorld)
    {
        uint actor = Id(pawn), raw = Id(weapon);
        if (!_items.TryGetValue(raw, out var escrow) || escrow.Pawn != actor || !dropIfActive() || !inWorld()) return false;
        if (new CHandle<CCSWeaponBase>(raw).Value is not { IsValid: true } detached || Id(detached) != raw ||
            detached.OwnerEntity.IsValid) return false;
        // Protect any partial detach too. ExactTransfer still refuses success until the raw
        // vector confirms release. A later observation can complete the no-AK rollback.
        escrow.Parked = true;
        detached.Removeable = false;
        detached.CanBePickedUp = false;
        return new CHandle<CCSPlayerPawn>(actor).Value is { IsValid: true, WeaponServices: { } ws } current &&
            Id(current) == actor && !ws.MyWeapons.Any(h => h.Raw == raw);
    }

    public bool IsProtected(uint pawn, uint weapon) => _items.TryGetValue(weapon, out var escrow) &&
        escrow.Pawn == pawn && escrow.Parked && new CHandle<CCSWeaponBase>(weapon).Value is
            { IsValid: true, Removeable: false } item && Id(item) == weapon && (!item.CanBePickedUp || escrow.Returning);

    public bool AllowsWorldReturn(uint pawn, uint weapon) => _items.TryGetValue(weapon, out var escrow) &&
        escrow.Pawn == pawn && escrow.Parked && escrow.Returning &&
        new CHandle<CCSPlayerPawn>(pawn).Value is { IsValid: true, Health: > 0, TeamNum: (byte)CsTeam.CounterTerrorist } actor &&
        Id(actor) == pawn && actor.WeaponServices is { PreventWeaponPickup: false } ws &&
        !ws.MyWeapons.Any(h => h.Value is not { IsValid: true } other || Id(other) != h.Raw ||
            other.As<CCSWeaponBase>().VData?.GearSlot == gear_slot_t.GEAR_SLOT_RIFLE);

    public bool Pickup(CCSPlayerPawn pawn, CCSWeaponBase weapon)
    {
        if (!_items.TryGetValue(Id(weapon), out var escrow) || escrow.Pawn != Id(pawn) || !escrow.Parked ||
            pawn.WeaponServices is not { PreventWeaponPickup: false } || pawn.AbsOrigin is not { } pos) return false;
        escrow.Returning = true;
        weapon.RequireUseToTouch = false;
        weapon.CanBePickedUp = true;
        if (escrow.Placed is not int placed || (long)Server.TickCount - placed >= 12)
        {
            escrow.Placed = Server.TickCount;
            // Present the *world item* to its owner. Native physics and the normal inventory
            // slot/anti-retouch checks still decide if it is acquired; never teleport the actor here.
            weapon.Teleport(new System.Numerics.Vector3(pos.X, pos.Y, pos.Z + 18f), velocity: System.Numerics.Vector3.Zero);
        }
        return true; // scheduled, NOT success; exact transfer observes engine ownership.
    }

    public void Release(uint pawn, uint weapon)
    {
        if (!_items.TryGetValue(weapon, out var escrow) || escrow.Pawn != pawn) return;
        if (escrow.Parked && new CHandle<CCSWeaponBase>(weapon).Value is { IsValid: true } gun && Id(gun) == weapon)
        {
            if (gun.OwnerEntity.Value is { IsValid: true } owner && Id(owner) == pawn)
            {
                if (!gun.Removeable) gun.Removeable = escrow.Removeable;
                if (!gun.RequireUseToTouch && escrow.Returning) gun.RequireUseToTouch = escrow.Use;
                gun.CanBePickedUp = escrow.Pickable;
            }
            else if (!gun.OwnerEntity.IsValid) gun.CanBePickedUp = false;
        }
        _items.Remove(weapon);
    }
}
