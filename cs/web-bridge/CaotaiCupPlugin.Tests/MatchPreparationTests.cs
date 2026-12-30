using CaotaiCup.Contracts.MatchRuntime;
using CaotaiCupPlugin.MatchRuntime;
using Xunit;

namespace CaotaiCupPlugin.Tests;

// Other telemetry tests also advance the process-wide live sequence.
[Collection("Match authority")]
public sealed class MatchPreparationTests
{
    [Fact]
    public void Scratch_projections_do_not_consume_the_live_event_sequence()
    {
        var options = global::CaotaiCupPlugin.CaotaiCupPlugin.CreatePluginJsonOptions();
        long Next() => MatchRuntimeTelemetry.AttachRoundIdentity(
            new { damage = 1 }, MatchRuntimeSnapshot.Empty, options).GetProperty("eventSequence").GetInt64();

        long before = Next();
        global::CaotaiCupPlugin.CaotaiCupPlugin.RehearseTelemetry();
        global::CaotaiCupPlugin.CaotaiCupPlugin.RehearseHistory();
        Assert.Equal(before + 1, Next());
    }
}
