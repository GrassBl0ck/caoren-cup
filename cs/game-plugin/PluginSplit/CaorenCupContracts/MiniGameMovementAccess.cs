namespace CaorenCup.Contracts;

/// <summary>Release mini-game input and movement before a server command changes a player's movement.</summary>
public static class MiniGameMovementAccess
{
    private sealed record Registration(object Owner, Action<int> Close);
    private static Registration? _registered;

    public static void Publish(object owner, Action<int> close)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentNullException.ThrowIfNull(close);
        if (Interlocked.CompareExchange(ref _registered, new(owner, close), null) is { } current &&
            !ReferenceEquals(current.Owner, owner))
            throw new InvalidOperationException("A mini-game movement handler is already registered.");
    }

    public static void Withdraw(object owner)
    {
        if (Volatile.Read(ref _registered) is { } current && ReferenceEquals(current.Owner, owner))
            Interlocked.CompareExchange(ref _registered, null, current);
    }

    public static void CloseForMovementChange(int slot) => Volatile.Read(ref _registered)?.Close(slot);
}
