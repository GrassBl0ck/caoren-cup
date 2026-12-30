namespace CaotaiCup.Contracts;

public sealed record FirstRoundGuideMatch(string MatchId, string ModeId)
{
    // A null roster means the engine teams determine participation, as for local modes.
    public IReadOnlySet<ulong>? ParticipantRoster { get; init; }
}
public sealed record FirstRoundGuideView(long Sequence, string ModeId);

public interface ICaotaiCupFirstRoundGuide
{
    FirstRoundGuideView? ViewFor(ulong steamId);
    bool HoldsRoundPresentation(string modeId);
    bool Acknowledge(ulong steamId, long sequence);
}

public static class CaotaiCupFirstRoundGuideAccess
{
    public static bool SupportsMode(string modeId) => modeId is
        "unbalanced" or "chaos" or "undercover" or "random" or "ability" or "infection";

    public static ICaotaiCupFirstRoundGuide? TryGet() =>
        CaotaiCupCoreAccess.TryGet() as ICaotaiCupFirstRoundGuide;
}
