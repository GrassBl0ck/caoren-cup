using CaorenCup.Gamemodes.Infection;
using Xunit;
using State = CaorenCup.Gamemodes.Infection.InfectionEquipmentAkRetirement.State;

namespace CaorenCup.GamePlugin.Tests;

public sealed class InfectionEquipmentAkRetirementTests
{
    [Fact]
    public void Active_drop_waits_for_owner_to_clear_before_deletion_and_for_entity_to_leave()
    {
        var retirement = new InfectionEquipmentAkRetirement();
        var state = new State(Live: true, InventoryKnown: true, Carried: true, Owned: true, ExactActive: true);
        var calls = new List<string>();
        bool Poll() => retirement.Advance(() => state, () =>
        {
            calls.Add("drop");
            state = state with { Carried = false, ExactActive = false };
        }, () => calls.Add("remove"));

        Assert.False(Poll());
        Assert.False(Poll());
        Assert.Equal(["drop"], calls);

        state = state with { Owned = false };
        Assert.False(Poll());
        Assert.False(Poll());
        Assert.Equal(["drop", "remove"], calls);

        state = state with { Live = false };
        Assert.True(Poll());
        Assert.Equal(["drop", "remove"], calls);
    }

    [Fact]
    public void Nonactive_loan_requires_a_verified_selection_before_one_drop_and_removal()
    {
        var retirement = new InfectionEquipmentAkRetirement();
        var state = new State(Live: true, InventoryKnown: true, Carried: true, Owned: true, ExactActive: false);
        var calls = new List<string>();
        bool Poll() => retirement.Advance(() => state, () =>
        {
            calls.Add("drop");
            state = state with { Carried = false, Owned = false, ExactActive = false };
        }, () =>
        {
            calls.Add("remove");
            state = state with { Live = false };
        }, () =>
        {
            calls.Add("select");
            state = state with { ExactActive = true };
            return true;
        });

        Assert.True(Poll());
        Assert.True(Poll());
        Assert.Equal(["select", "drop", "remove"], calls);
    }

    [Fact]
    public void Successful_selector_reply_without_native_confirmation_does_not_authorize_later_drop()
    {
        var retirement = new InfectionEquipmentAkRetirement();
        var state = new State(Live: true, InventoryKnown: true, Carried: true, Owned: true, ExactActive: false);
        int selections = 0;
        static void UnexpectedMutation() => throw new InvalidOperationException("Unconfirmed selection must not mutate inventory.");
        bool Poll() => retirement.Advance(() => state, UnexpectedMutation, UnexpectedMutation, () =>
        {
            selections++;
            return true; // The exact AK still did not become active in the reread.
        });

        Assert.False(Poll());
        state = state with { ExactActive = true }; // An external action put the AK in hand later.
        Assert.False(Poll());
        Assert.Equal(1, selections);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void An_invalid_entity_does_not_settle_until_its_inventory_proves_detachment(bool inventoryKnown, bool carried)
    {
        var retirement = new InfectionEquipmentAkRetirement();
        var state = new State(Live: false, InventoryKnown: inventoryKnown, Carried: carried, Owned: false, ExactActive: false);
        static void Unexpected() => throw new InvalidOperationException("Invalid weapon must not be mutated.");

        Assert.False(retirement.Advance(() => state, Unexpected, Unexpected));
        Assert.True(retirement.Advance(() => state with { InventoryKnown = true, Carried = false }, Unexpected, Unexpected));
    }
}
