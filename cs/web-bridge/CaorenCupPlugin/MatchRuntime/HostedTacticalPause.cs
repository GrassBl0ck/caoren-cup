using CaorenCup.Contracts.MatchRuntime;

namespace CaorenCupPlugin.MatchRuntime;

internal sealed class HostedTacticalPause
{
    private MatchEvent? _confirmed;
    private double _deadline;

    internal bool IsDue(FormalMatchRuntime runtime, bool enginePaused, double now)
    {
        if (!runtime.IsActive || runtime.Snapshot.PauseState != MatchPauseState.TacticalPaused)
            return false;

        // A request can wait for the next freeze. Count from engine confirmation,
        // and bind the deadline to this exact pause even after a same-map restart.
        var request = runtime.Events.LastOrDefault(item => item.Type == "pause_started");
        if (request is null) return false;
        if (!ReferenceEquals(request, _confirmed))
        {
            if (!enginePaused) return false;
            _confirmed = request;
            _deadline = now + PauseCoordinator.TacticalPauseDuration.TotalSeconds;
        }
        return now >= _deadline;
    }
}
