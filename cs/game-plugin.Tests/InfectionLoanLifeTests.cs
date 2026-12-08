using CaorenCup.Gamemodes.Infection;
using Xunit;
using static CaorenCup.Gamemodes.Infection.InfectionEquipmentExactTransfer;

namespace CaorenCup.GamePlugin.Tests;

public sealed class InfectionLoanLifeTests
{
    private static readonly Item Rifle = new(Pawn: 0x701, Weapon: 0x902);

    [Fact]
    public void Reentrant_spawn_cannot_confirm_a_native_attachment_to_the_same_pawn_handle()
    {
        var generation = new InfectionLoanLife(slot: 3);
        var port = new Inventory(generation);
        var transfer = new InfectionEquipmentExactTransfer();
        Assert.True(transfer.Park(port, Rifle));

        port.OnPickup = () =>
        {
            Assert.False(transfer.Reequip(port, Rifle));
            generation.Invalidate("player_spawn");
            return new State(true, true, Rifle.Pawn, false);
        };
        Assert.False(transfer.Reequip(port, Rifle));
        generation.Invalidate("round_start");
        Assert.Equal("player_spawn", generation.Boundary);
        Assert.False(transfer.Reequip(port, Rifle));
        Assert.Equal(1, port.Pickups);
        Assert.Equal(0, port.Releases);

        transfer.Discard(port, Rifle);
        transfer.Discard(port, Rifle);
        Assert.Equal(1, port.Releases);
    }

    [Fact]
    public void Same_life_can_settle_an_async_native_pickup_once()
    {
        var generation = new InfectionLoanLife(slot: 3);
        var port = new Inventory(generation);
        var transfer = new InfectionEquipmentExactTransfer();
        Assert.True(transfer.Park(port, Rifle));
        port.OnPickup = () => new State(true, false, null, true);

        Assert.False(transfer.Reequip(port, Rifle));
        port.Current = new State(true, true, Rifle.Pawn, false);
        Assert.True(transfer.Reequip(port, Rifle));
        Assert.False(transfer.Reequip(port, Rifle));
        Assert.Equal(1, port.Pickups);
        Assert.Equal(1, port.Releases);
    }

    private sealed class Inventory(InfectionLoanLife generation) : Port
    {
        internal State Current = new(true, true, Rifle.Pawn, false);
        internal Func<State>? OnPickup;
        internal int Pickups;
        internal int Releases;
        private bool _reserved;

        public bool MayMove => generation.Restorable;
        public State Read(Item item) => Current;
        public bool Reserve(Item item) => _reserved = true;
        public bool Protected(Item item) => _reserved;

        public bool Detach(Item item)
        {
            Current = new State(true, false, null, true);
            return true;
        }

        public bool PickUp(Item item)
        {
            Pickups++;
            Current = OnPickup!();
            return true;
        }

        public void Release(Item item)
        {
            _reserved = false;
            Releases++;
        }
    }
}
