using Caoren;
using CaotaiCup.Gamemodes.Ability;
using Xunit;

namespace CaotaiCup.GamePlugin.Tests;

public sealed class AbilitySyncInboxTests
{
    private static AbilitySyncBeginEnvelope Begin(string id, string match) =>
        new(1, id, match, 1, "test", true, [], 1, new string('a', 64));

    [Fact]
    public void New_begin_discards_uncommitted_seats_and_late_commit_cannot_consume_new_delivery()
    {
        var inbox = new CaotaiCupAbilityPlugin.AbilitySyncInbox();
        inbox.Begin(Begin("old", "A"));
        inbox.Begin(Begin("new", "B"));
        Assert.Null(inbox.Find("old"));
        Assert.Null(inbox.Take("old"));
        Assert.Equal("B", inbox.Take("new")?.Begin.MatchId);
        Assert.Null(inbox.Take("new"));
    }

    [Fact]
    public void Only_latest_success_can_replay_a_commit_for_the_active_content()
    {
        var inbox = new CaotaiCupAbilityPlugin.AbilitySyncInbox();
        var active = new AbilitySyncConfig
        {
            MatchId = "B", Revision = 1, SyncId = "first", ContentDigest = new string('a', 64),
        };
        var first = new AbilitySyncCommitEnvelope("first", active.ContentDigest);
        var retry = first with { SyncId = "retry" };
        inbox.Confirm(active);
        Assert.NotNull(inbox.Replay(first, active));
        inbox.Begin(Begin("retry", "B"));
        Assert.Null(inbox.Replay(first, active));
        Assert.NotNull(inbox.Take("retry"));
        inbox.Confirm(active with { SyncId = "retry" });
        Assert.Null(inbox.Replay(first, active));
        Assert.Equal("retry", inbox.Replay(retry, active)?.SyncId);
        Assert.Null(inbox.Replay(retry with { ContentDigest = "wrong" }, active));
        Assert.Null(inbox.Replay(retry, null));
        inbox.Clear();
        Assert.Null(inbox.Replay(retry, active));
    }
}
