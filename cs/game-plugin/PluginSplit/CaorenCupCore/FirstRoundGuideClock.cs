using CaorenCup.Contracts;

namespace CaorenCup.Core;

internal sealed class FirstRoundGuideClock
{
    private const float ReadingSeconds = 120;
    private const float ReadySeconds = 20;
    private readonly HashSet<ulong> _acknowledged = [];
    private long _sequence;
    private string? _lastMatchId;
    private FirstRoundGuideView? _view;
    private bool _ready;
    internal float Deadline { get; private set; }
    internal bool IsOpen => _view is not null;
    internal bool HoldsRoundPresentation(string modeId) => !_ready && _view?.ModeId == modeId;

    internal bool HasOpened(string matchId) => _lastMatchId == matchId;

    internal float? Begin(FirstRoundGuideMatch match, float now)
    {
        if (HasOpened(match.MatchId)) return null;
        _lastMatchId = match.MatchId;
        _acknowledged.Clear();
        _view = new(++_sequence, match.ModeId);
        _ready = false;
        Deadline = now + ReadingSeconds;
        return Deadline;
    }

    internal FirstRoundGuideView? ViewFor(ulong steamId) => _acknowledged.Contains(steamId) ? null : _view;

    internal bool Acknowledge(ulong steamId, long sequence, float now) =>
        _view?.Sequence == sequence && now < Deadline && _acknowledged.Add(steamId);

    internal float? Update(float now, IReadOnlyCollection<ulong> onlineParticipants, IReadOnlySet<ulong>? roster = null)
    {
        if (!IsOpen) return null;
        if (now >= Deadline)
        {
            End();
            return null;
        }
        if (_ready) return null;
        var eligible = roster is null ? onlineParticipants : onlineParticipants.Where(roster.Contains).ToArray();
        if (eligible.Count == 0 || !eligible.All(_acknowledged.Contains)) return null;
        _ready = true;
        Deadline = now + ReadySeconds;
        return Deadline;
    }

    internal void End()
    {
        _view = null;
        _acknowledged.Clear();
    }
}
