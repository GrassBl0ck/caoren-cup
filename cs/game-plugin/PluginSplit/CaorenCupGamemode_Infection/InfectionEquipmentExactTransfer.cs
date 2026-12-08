namespace CaorenCup.Gamemodes.Infection;

// Full entity serials, not slots or designer names. The port must reserve protected
// storage before detach and use native pickup; confirmation can span ticks.
internal sealed class InfectionEquipmentExactTransfer
{
    internal readonly record struct Item(uint Pawn, uint Weapon);
    internal readonly record struct State(bool Exists, bool Carried, uint? Owner, bool SlotAvailable, bool InventoryKnown = true);
    internal interface Port
    {
        bool Available => true;
        bool MayMove => Available;
        State Read(Item item);
        bool Reserve(Item item);
        bool Detach(Item item);
        bool Protected(Item item);
        bool PickUp(Item item);
        void Release(Item item);
    }
    private enum Phase { Parking, Parked, PickingUp, Releasing }
    private readonly Dictionary<Item, Phase> _items = [];

    internal bool Park(Port port, Item item)
    {
        if (!port.MayMove || port.Read(item) is not { Exists: true, InventoryKnown: true, Carried: true } before || before.Owner != item.Pawn ||
            _items.Keys.Any(i => i.Pawn == item.Pawn || i.Weapon == item.Weapon) ||
            !_items.TryAdd(item, Phase.Parking)) return false;
        bool reserved = false, keep = false;
        try
        {
            if (!port.Reserve(item)) return false;
            reserved = true;
            bool native = port.MayMove && port.Detach(item);
            if (!port.Available) return false;
            var now = port.Read(item);
            if (!native && now.Exists && now.Carried && now.Owner == item.Pawn) return false;
            if (!native || now is not { Exists: true, InventoryKnown: true, Carried: false, Owner: null } || !port.Protected(item))
                throw new InvalidOperationException("暂存后未得到无主且受保护的同一武器。");
            keep = true;
            return true;
        }
        finally
        {
            // On a partial native failure keep the escrow protected for the close sweep.
            if (reserved && !keep && (!port.Available || port.Read(item) is { Exists: true } partial &&
                (!partial.InventoryKnown || !partial.Carried || partial.Owner != item.Pawn))) keep = true;
            if (keep) _items[item] = Phase.Parked;
            else if (reserved) Release(port, item);
            else _items.Remove(item);
        }
    }

    internal bool Reequip(Port port, Item item)
    {
        if (!port.MayMove || !_items.TryGetValue(item, out var phase) || phase != Phase.Parked) return false;
        var before = port.Read(item);
        if (before is { Exists: true, InventoryKnown: true, Carried: true } && before.Owner == item.Pawn)
        { Release(port, item); return true; } // A previous native attempt attached but its cleanup threw.
        if (before is not { Exists: true, InventoryKnown: true, Carried: false, Owner: null, SlotAvailable: true } || !port.Protected(item))
            return false;
        _items[item] = Phase.PickingUp;
        try
        {
            // Report success only from native postconditions. Do not trust a true result by itself.
            if (!port.MayMove) return false;
            port.PickUp(item);
            if (!port.MayMove) return false;
            var after = port.Read(item);
            if (after is { Exists: true, InventoryKnown: true, Carried: true } && after.Owner == item.Pawn)
            { Release(port, item); return true; }
            if (after is not { Exists: true, InventoryKnown: true, Carried: false, Owner: null } || !port.Protected(item))
                throw new InvalidOperationException("原件拾取改变了非预期所有权或破坏暂存保护。");
            return false;
        }
        finally
        {
            if (_items.ContainsKey(item)) _items[item] = Phase.Parked;
        }
    }

    internal void Discard(Port port, Item item)
    {
        if (_items.TryGetValue(item, out var phase) && phase == Phase.Parked) Release(port, item);
    }

    private void Release(Port port, Item item)
    {
        _items[item] = Phase.Releasing;
        try { port.Release(item); }
        catch { _items[item] = Phase.Parked; throw; }
        _items.Remove(item);
    }
}
