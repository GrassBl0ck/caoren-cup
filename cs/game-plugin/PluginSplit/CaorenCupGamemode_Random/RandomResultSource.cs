using CaorenCup.Contracts;

namespace CaorenCup.Gamemodes.Random;

public sealed partial class CaorenCupRandomPlugin : IEntertainmentSource
{
    public MatchBook Results => _book;
    public TicketBalance? Wallet(string id) => _match.Wallet(id);
}

public sealed partial class RandomMatch
{
    // HUD reads must not deal a new hand, start a round or pay a disconnected player.
    internal TicketBalance? Wallet(string id)
    {
        lock (_gate)
        {
            if (!Running || !RoundOpen || Trading || !_players.TryGetValue(id, out var p) || p.Round != Round)
                return null;
            return new(Round, p.Coupons, p.PerformanceCoupons, Settings.PerformanceCap);
        }
    }
}
