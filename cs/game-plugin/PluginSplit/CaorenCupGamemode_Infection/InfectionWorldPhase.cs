namespace CaorenCup.Gamemodes.Infection;

// Managed fence only. Neither a false simulation sample (pause/hibernation included) nor a
// map name comparison identifies a new entity epoch. Only OnMapStart may advance it.
internal sealed class InfectionWorldPhase
{
    internal bool Live { get; private set; }
    internal long Epoch { get; private set; }
    private bool _awaitMapStart;

    internal bool ObserveWorldUpdate(bool simulating) => Live = simulating && !_awaitMapStart;
    internal void Suspend() => Live = false;

    internal void MapEnded()
    {
        Suspend();
        _awaitMapStart = true;
    }

    internal void MapStarted()
    {
        Suspend();
        Epoch++;
        _awaitMapStart = false;
    }
}
