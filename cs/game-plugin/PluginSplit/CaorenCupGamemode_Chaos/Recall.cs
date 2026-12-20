using System.Numerics;
namespace CaorenCup.Gamemodes.Chaos;

internal enum Stage { Carnival, Recall, Live }

// Elapsed time is the round's pause-aware stopwatch, not the engine time scale.
internal readonly record struct PhaseClock(int Seconds)
{
    public Stage At(double elapsed) => elapsed < Seconds ? Stage.Carnival :
        elapsed < Seconds + 5 ? Stage.Recall : Stage.Live;
    public int LiveSeconds(double speed) => speed == 1 ? 115 : 210;
    public int InitialSeconds(double speed) =>
        (int)Math.Round((Seconds + 5) * speed + LiveSeconds(speed));

}

// Relative flight time changes with distance; every player shares one unlock deadline.
internal sealed class Arc
{
    private readonly Vector3 _from, _to;
    private readonly double _start;
    private readonly float _rise;
    public double Landed { get; }
    public Arc(Vector3 from, Vector3 to, double start, double unlock)
    {
        _from = from;
        _to = to;
        _start = start;
        float distance = Vector3.Distance(from, to);
        _rise = Math.Min(320, distance * 0.14f);
        double seconds = Math.Clamp(distance / 1100, 2, 3);
        Landed = Math.Max(start, Math.Min(unlock - 2, start + seconds));
    }
    public Vector3 Point(double now)
    {
        if (now >= Landed) return _to;
        if (now <= _start) return _from;
        float fraction = (float)((now - _start) / (Landed - _start));
        float eased = fraction * fraction * (3 - 2 * fraction);
        var point = _from + (_to - _from) * eased;
        point.Z += _rise * 4 * eased * (1 - eased);
        return point;
    }
}
