using Xunit;

namespace CaotaiCupPlugin.Tests;

public sealed class AbilityDeliveryTests
{
    private static readonly AbilitySyncProtocol.AbilitySyncBeginEnvelope Begin =
        new(1, "first", "match", 1, "v1", true, [], 1, new string('a', 64));

    private static AbilitySyncFinalAckEnvelope Ack(string id) => new()
    {
        SyncId = id, MatchId = Begin.MatchId, Revision = Begin.Revision,
        ContentDigest = Begin.ContentDigest, AppliedSeatCount = 1, Status = "success",
    };

    [Fact]
    public void Only_current_delivery_can_finish_once_even_with_identical_content()
    {
        var pending = new PendingAbilitySync();
        var order = new HeartbeatResponseOrder();
        var retry = Begin with { SyncId = "retry" };
        pending.Begin(Begin, 0);
        pending.Begin(retry, 0);
        Assert.Null(pending.TakeMatching(Ack("first"), order));
        var invalid = Ack("retry");
        invalid.Status = "unknown";
        Assert.Null(pending.TakeMatching(invalid, order));
        invalid.Status = "failed";
        invalid.AppliedSeatCount = -1;
        Assert.Null(pending.TakeMatching(invalid, order));
        Assert.Same(retry, pending.TakeMatching(Ack("retry"), order));
        Assert.Null(pending.TakeMatching(Ack("retry"), order));
        Assert.Null(pending.TakeMatching(Ack("first"), order));
    }

    [Fact]
    public void Clear_and_generation_change_retire_pending_ack()
    {
        var pending = new PendingAbilitySync();
        var order = new HeartbeatResponseOrder();
        pending.Begin(Begin, 0);
        pending.Clear();
        Assert.Null(pending.TakeMatching(Ack("first"), order));
        pending.Begin(Begin, 0);
        order.BeginBarrier();
        Assert.Null(pending.TakeMatching(Ack("first"), order));
        pending.Begin(Begin, order.NextRequest().BarrierGeneration);
        Assert.Same(Begin, pending.TakeMatching(Ack("first"), order));
    }

    [Theory]
    [InlineData("ABILITY_SYNC")]
    [InlineData("ABILITY_SYNC_CLEAR")]
    public async Task Discarded_heartbeat_cannot_change_roster_or_consume_fresh_retry(string type)
    {
        var gate = new HeartbeatCommandTransactionGate();
        var response = new PluginHeartbeatResponse
        {
            MatchId = "match", Commands = [new PluginCommand { Id = "delivery", Type = type }],
        };
        var applied = 0;
        Task Deliver(HeartbeatResponseDisposition disposition) => gate.ProcessResponseAsync(
            response, disposition, _ =>
            {
                applied++;
                return Task.FromResult(PluginCommandExecutionResult.Completed);
            }, _ => throw new InvalidOperationException(), _ => throw new InvalidOperationException());

        await Deliver(HeartbeatResponseDisposition.Expired);
        await Deliver(HeartbeatResponseDisposition.Stale);
        Assert.Equal(0, applied);
        await Deliver(HeartbeatResponseDisposition.Ready);
        Assert.Equal(1, applied);
    }
}
