namespace CaorenCup.Contracts;

public sealed record FirstRoundGuideMatch(string MatchId, string ModeId)
{
    // A null roster means the engine teams determine participation, as for local modes.
    public IReadOnlySet<ulong>? ParticipantRoster { get; init; }
}
public sealed record FirstRoundGuideView(long Sequence, string ModeId);

public interface ICaorenCupFirstRoundGuide
{
    FirstRoundGuideView? ViewFor(ulong steamId);
    bool HoldsRoundPresentation(string modeId);
    bool Acknowledge(ulong steamId, long sequence);
}

public static class CaorenCupFirstRoundGuideAccess
{
    public static bool SupportsMode(string modeId) => modeId is
        "unbalanced" or "chaos" or "undercover" or "random" or "ability" or "infection";

    public static ICaorenCupFirstRoundGuide? TryGet() =>
        CaorenCupCoreAccess.TryGet() as ICaorenCupFirstRoundGuide;
}
