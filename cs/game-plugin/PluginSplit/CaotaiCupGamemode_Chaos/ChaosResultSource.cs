using CaotaiCup.Contracts;

namespace CaotaiCup.Gamemodes.Chaos;

public sealed partial class ChaosPlugin : IEntertainmentSource
{
    public MatchBook Results => _book;
}
