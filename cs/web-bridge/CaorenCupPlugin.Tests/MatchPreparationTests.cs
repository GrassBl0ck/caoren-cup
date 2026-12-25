using CaorenCup.Contracts.MatchRuntime;
using CaorenCupPlugin.MatchRuntime;
using Xunit;

namespace CaorenCupPlugin.Tests;

// Other telemetry tests also advance the process-wide live sequence.
[Collection("Match authority")]
public sealed class MatchPreparationTests
{
    [Fact]
    public void Scratch_projections_do_not_consume_the_live_event_sequence()
    {
        var options = global::CaorenCupPlugin.CaorenCupPlugin.CreatePluginJsonOptions();
        long Next() => MatchRuntimeTelemetry.AttachRoundIdentity(
            new { damage = 1 }, MatchRuntimeSnapshot.Empty, options).GetProperty("eventSequence").GetInt64();

        long before = Next();
        global::CaorenCupPlugin.CaorenCupPlugin.RehearseTelemetry();
        global::CaorenCupPlugin.CaorenCupPlugin.RehearseHistory();
        Assert.Equal(before + 1, Next());
    }
}
