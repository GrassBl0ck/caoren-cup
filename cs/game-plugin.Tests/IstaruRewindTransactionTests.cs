using Caoren.AbilityMode;
using Xunit;

namespace CaotaiCup.GamePlugin.Tests;

public sealed class IstaruRewindTransactionTests
{
    [Fact]
    public void Rollback_undoes_the_failed_step_and_predecessors_in_reverse_order()
    {
        var events = new List<string>();
        var transaction = new IstaruRewindTransaction();
        transaction.Apply("release weapons", () => events.Add("detach"), () => events.Add("reattach"));
        transaction.Apply("restore life", () => events.Add("revive"), () => events.Add("restore old life"));
        Assert.Throws<InvalidOperationException>(() => transaction.Apply("set clock", () =>
        {
            events.Add("move clock");
            throw new InvalidOperationException();
        }, () => events.Add("restore clock")));

        Assert.Equal("set clock", transaction.StepInProgress);
        Assert.Empty(transaction.Rollback());
        Assert.Equal(["detach", "revive", "move clock", "restore clock", "restore old life", "reattach"], events);
    }

    [Fact]
    public void Rollback_continues_after_an_undo_error_and_commit_discards_pending_compensation()
    {
        var remainingRestored = false;
        var transaction = new IstaruRewindTransaction();
        transaction.Apply("earlier", () => { }, () => remainingRestored = true);
        transaction.Apply("broken", () => { }, () => throw new InvalidOperationException("engine refused"));
        var failure = Assert.Single(transaction.Rollback());
        Assert.Equal("broken", failure.Message);
        Assert.Equal("engine refused", failure.InnerException?.Message);
        Assert.True(remainingRestored);

        transaction.Apply("set result", () => remainingRestored = false, () => remainingRestored = true);
        transaction.Commit();
        Assert.Empty(transaction.Rollback());
        Assert.False(remainingRestored);
    }
}
