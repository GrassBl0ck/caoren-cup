using CaorenCup.Contracts;

namespace CaorenCup.Gamemodes.Chaos;

public sealed partial class ChaosPlugin : IEntertainmentSource
{
    public MatchBook Results => _book;
}
