namespace CaorenCup.Contracts;

public sealed record PointTransaction(string Actor, int Side, string Kind, int Value, int BalanceBefore,
    int BalanceAfter, int? MoneyBefore = null, int? MoneyAfter = null, bool PauseRequested = false);

// Consumers may only copy immutable results. Never let a stats subscriber alter the game.
public static class MatchJournal
{
    public static bool Enabled => Report is not null;
    public static event Action<MatchReview>? Report;
    public static event Action<string>? Finished;
    public static event Action<string,string,string,int>? Objective;
    public static event Action<PointTransaction>? Transaction;
    public static event Action<string, string>? Adjustment;
    public static void Points(PointTransaction transaction)
    {
        try { Transaction?.Invoke(transaction); } catch { }
    }
    public static void Adjust(string mode, string description)
    {
        try { Adjustment?.Invoke(mode, description); } catch { }
    }

    public static void Publish(MatchReview review) { try { Report?.Invoke(review); } catch { } }
    public static void Finish(string mode) { try { Finished?.Invoke(mode); } catch { } }
    public static void Record(string mode, string actor, string action, int value)
    {
        try { Objective?.Invoke(mode, actor, action, value); } catch { }
    }
}
