using CaotaiCup.Contracts.MatchRuntime;

namespace CaotaiCup.Contracts;

public interface ICaotaiCupFormalMatch
{
    FormalMatchRuntime FormalMatch { get; }
}
