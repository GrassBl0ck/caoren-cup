using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using static CaorenCup.Gamemodes.Infection.InfectionEquipmentExactTransfer;

namespace CaorenCup.Gamemodes.Infection;

// Target-version binding, not a guessed offset. The installer must supply native, tested
// protection against ground cleanup and a synchronous normal pickup of the given entity.
internal interface IInfectionEquipmentNativeInventory
{
    bool Reserve(CCSPlayerPawn pawn, CCSWeaponBase weapon);
    bool Park(CCSPlayerPawn pawn, CCSWeaponBase weapon, Func<bool> dropIfActive, Func<bool> inWorld);
    bool IsProtected(uint pawn, uint weapon);
    bool Pickup(CCSPlayerPawn pawn, CCSWeaponBase weapon);
    void Release(uint pawn, uint weapon);
    bool WorldReturn => false;
    bool AllowsWorldReturn(uint pawn, uint weapon) => false;
}

internal sealed class InfectionEquipmentCssWeaponTransfer(IInfectionEquipmentNativeInventory native) : IInfectionEquipmentWeaponTransfer
{
    private readonly InfectionEquipmentExactTransfer _transfer = new();
    private static uint Id(CEntityInstance entity) => entity.EntityHandle.Raw;

    public bool MayReturnAcrossTicks => native.WorldReturn;
    public bool AllowsWorldReturn(uint pawn, uint weapon) => native.AllowsWorldReturn(pawn, weapon);
    public bool TryPark(uint pawn, uint weapon, Func<bool> inWorld, Func<bool> sameLife) =>
        _transfer.Park(new NativePort(native, inWorld, sameLife), new(pawn, weapon));
    public bool TryReequip(uint pawn, uint weapon, Func<bool> inWorld, Func<bool> sameLife) =>
        _transfer.Reequip(new NativePort(native, inWorld, sameLife), new(pawn, weapon));
    public void Discard(uint pawn, uint weapon) => _transfer.Discard(new NativePort(native, () => true, () => false), new(pawn, weapon));

    // Guards belong to this invocation, not to a mutable field shared by different players.
    private sealed class NativePort(IInfectionEquipmentNativeInventory native, Func<bool> inWorld, Func<bool> sameLife) : Port
    {
        public bool Available => inWorld();
        public bool MayMove => Available && sameLife();
        private static CCSPlayerPawn? Pawn(uint id) => new CHandle<CCSPlayerPawn>(id).Value is { IsValid: true } p && Id(p) == id ? p : null;
        private static CCSWeaponBase? Weapon(uint id) => new CHandle<CCSWeaponBase>(id).Value is { IsValid: true } w && Id(w) == id ? w : null;

        public State Read(Item key)
        {
            var gun = Weapon(key.Weapon);
            var pawn = Pawn(key.Pawn);
            var ws = pawn?.WeaponServices;
            // A non-null but unresolvable owner is neither detached nor proven to be this pawn.
            uint? owner = gun?.OwnerEntity.IsValid != true ? null :
                gun.OwnerEntity.Value is { IsValid: true } entity && Id(entity) == gun.OwnerEntity.Raw ? Id(entity) : uint.MaxValue;
            return new(gun is not null, ws?.MyWeapons.Any(w => w.Raw == key.Weapon) == true, owner,
                ws is { PreventWeaponPickup: false } && !ws.MyWeapons.Any(w => w.Value is not { IsValid: true } other ||
                    Id(other) != w.Raw || other.As<CCSWeaponBase>().VData?.GearSlot == gear_slot_t.GEAR_SLOT_RIFLE),
                pawn is null || ws is not null);
        }
        private (CCSPlayerPawn Pawn, CCSWeaponBase Gun)? Active(Item key) => MayMove &&
            Pawn(key.Pawn) is { ItemServices: not null, WeaponServices: { PreventWeaponPickup: false } ws } p &&
            ws.ActiveWeapon.Raw == key.Weapon && ws.MyWeapons.Count(h => h.Raw == key.Weapon) == 1 &&
            Weapon(key.Weapon) is { } w && w.VData?.GearSlot == gear_slot_t.GEAR_SLOT_RIFLE &&
            w.OwnerEntity.Value is { IsValid: true } owner && Id(owner) == key.Pawn ? (p, w) : null;

        public bool Reserve(Item key) => Active(key) is { } exact && native.Reserve(exact.Pawn, exact.Gun);
        public bool Detach(Item key)
        {
            if (Active(key) is not { } exact) return false;
            return native.Park(exact.Pawn, exact.Gun, () =>
            {
                if (Active(key) is not { } current || current.Pawn.ItemServices is not { } items) return false;
                items.As<CCSPlayer_ItemServices>().DropActivePlayerWeapon(current.Gun);
                return true;
            }, inWorld);
        }
        public bool Protected(Item key) => native.IsProtected(key.Pawn, key.Weapon);
        public bool PickUp(Item key)
        {
            if (!MayMove || Read(key) is not { Exists: true, Carried: false, Owner: null, SlotAvailable: true } ||
                Pawn(key.Pawn) is not { Health: > 0 } p || Weapon(key.Weapon) is not { } w) return false;
            if (native.WorldReturn) return native.Pickup(p, w);
            bool before = w.CanBePickedUp;
            if (!before) w.CanBePickedUp = true;
            try { return native.Pickup(p, w); }
            finally
            {
                if (!before && Available && Weapon(key.Weapon) is { CanBePickedUp: true } fresh &&
                    (MayMove || !fresh.OwnerEntity.IsValid)) fresh.CanBePickedUp = false;
            }
        }
        public void Release(Item key) => native.Release(key.Pawn, key.Weapon);
    }
}
