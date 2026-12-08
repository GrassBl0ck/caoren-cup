namespace CaorenCup.Gamemodes.Infection;

// One token per exact transaction, shared by the opening and the eventual native ledger.
// CSS invokes these on the game thread; the busy bit excludes synchronous native re-entry.
internal sealed class InfectionLoanLife(int slot)
{
    // Used only to revoke a tracked token on a native disconnect with no resolvable raw.
    internal int Slot { get; } = slot;
    internal string? Boundary { get; private set; }
    internal bool Restorable => Boundary is null;
    private bool _busy;

    internal static bool TeamEventEndsGuardLife(int from, int to, int guard, bool disconnect) =>
        disconnect || from != guard || to != guard;

    internal void Invalidate(string boundary) => Boundary ??= boundary;
    internal bool Enter()
    {
        if (_busy) return false;
        _busy = true;
        return true;
    }
    internal void Exit() => _busy = false;
}
