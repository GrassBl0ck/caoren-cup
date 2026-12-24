namespace CaorenCup.Contracts;

public readonly record struct RoundIdentity(Guid Match, int Number, int Attempt);
public enum RoundEventKind { Damage, Kill, Purchase, Reroll, BaseUpgrade, Exchange, Sale, Undo }
public readonly record struct RoundEventId(RoundIdentity Round, RoundEventKind Kind, long Sequence);
public readonly record struct RoundEntry(string Owner, int Amount, string Target);

// Owned by one game mode on the game thread (or under RandomMatch's lock).
// An event belongs to its source, not to whichever listener happened to receive it.
public sealed class RoundJournal
{
    private readonly Dictionary<RoundEventId, RoundEntry> _entries = [];
    private Guid _match;
    private int _attempt;
    public RoundIdentity Current { get; private set; }

    public void Start(string? matchId = null)
    {
        Stop();
        _match = Guid.TryParse(matchId, out var id) && id != Guid.Empty ? id : Guid.NewGuid();
    }

    public void Begin(int number)
    {
        if (_match == Guid.Empty || number < 1) throw new InvalidOperationException("没有有效对局或回合。");
        _entries.Clear();
        Current = new(_match, number, ++_attempt);
    }

    public void End()
    {
        Current = default;
        _entries.Clear();
    }

    public void Stop()
    {
        End();
        _match = Guid.Empty;
        _attempt = 0;
    }

    public bool TryRecord(RoundEventId id, RoundEntry entry) =>
        Current != default && id.Round == Current && id.Kind != RoundEventKind.Undo &&
        !string.IsNullOrWhiteSpace(entry.Owner) && _entries.TryAdd(id, entry);

    public bool TryUndo(RoundEventId purchase, string owner, out RoundEntry original)
    {
        original = default;
        if (purchase.Kind != RoundEventKind.Purchase || purchase.Round != Current ||
            !_entries.TryGetValue(purchase, out var entry) || entry.Owner != owner ||
            !_entries.TryAdd(purchase with { Kind = RoundEventKind.Undo }, entry)) return false;
        original = entry;
        return true;
    }

    public bool TryGet(RoundEventId id, out RoundEntry entry) => _entries.TryGetValue(id, out entry);
}
