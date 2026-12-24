namespace CaorenCup.Gamemodes.Random;

public sealed record CouponStatement(int Round, string PlayerId, int Opening, int Base, int Performance,
    int Exchanges, long Refunded, long Spent, int Closing)
{
    public long Adjustment { get; init; }
    public bool Balanced => (long)Opening + Base + Performance + Exchanges + Refunded - Spent + Adjustment == Closing;
}

public sealed partial class RandomMatch
{
    private readonly List<CouponStatement> _statements = [];

    private void CloseStatements()
    {
        foreach (var p in _players.Values)
        {
            // A disconnected participant can sit out a complete round. Never prepare a hand just to report it.
            _statements.Add(p.Round == Round
                ? new(Round, p.Id, p.OpeningBalance, p.Grant, p.PerformanceCoupons, p.Exchanges, p.Refunded, p.Spent, p.Coupons)
                    { Adjustment = p.RoundStats.GetValueOrDefault("adminCoupons") }
                : new(Round, p.Id, p.Coupons, 0, 0, 0, 0, 0, p.Coupons));
        }
    }

    public IReadOnlyList<CouponStatement> Statements()
    {
        lock (_gate) return _statements.ToArray();
    }

    public IReadOnlyDictionary<string, long> Contributions(string id)
    {
        lock (_gate)
            return _players.TryGetValue(id, out var player)
                ? new Dictionary<string, long>(player.Events)
                : new Dictionary<string, long>();
    }
}
