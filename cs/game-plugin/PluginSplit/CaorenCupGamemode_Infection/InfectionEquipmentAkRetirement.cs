namespace CaorenCup.Gamemodes.Infection;

// Observe the original pawn's raw vector independently of entity validity. Issuing a
// native operation is not completion: the same handle must disappear from both views.
internal sealed class InfectionEquipmentAkRetirement
{
    internal readonly record struct State(bool Live, bool InventoryKnown, bool Carried, bool Owned, bool ExactActive)
    {
        internal bool Detached => InventoryKnown && !Carried && !Owned;
    }

    private bool _dropIssued, _removeIssued;

    private bool _selectionRejected;
    internal bool Advance(Func<State> read, Action dropExact, Action removeExact, Func<bool>? selectExact = null)
    {
        static bool Held(State s) => s is { Live: true, InventoryKnown: true, Carried: true, Owned: true };
        var state = read();
        if (!_dropIssued && !_selectionRejected && Held(state))
        {
            if (!state.ExactActive && selectExact is not null)
            {
                _selectionRejected = true;
                bool selected = selectExact();
                state = read();
                _selectionRejected = !(selected && Held(state) && state.ExactActive);
            }
            if (!_selectionRejected && Held(state) && state.ExactActive)
            {
                _dropIssued = true;
                dropExact();
                state = read();
            }
        }
        if (!state.Detached) return false;
        if (!state.Live) return true;
        if (_removeIssued) return false;
        _removeIssued = true;
        removeExact();
        state = read();
        return state.Detached && !state.Live;
    }
}
