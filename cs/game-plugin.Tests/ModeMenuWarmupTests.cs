using CaorenCup.Contracts;
using CaorenCup.Features.InGameMenu;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class ModeMenuWarmupTests
{
    [Theory]
    [InlineData("competitive")]
    [InlineData("unbalanced")]
    [InlineData("rush")]
    [InlineData("duel")]
    [InlineData("chaos")]
    [InlineData("infection")]
    [InlineData("random")]
    [InlineData("ability")]
    public void Formal_modes_prepare_common_work_only_after_warmup_starts(string mode)
    {
        var queue = new ControlledQueue();
        var prepared = new List<string>();
        var warmer = new ModeMenuWarmup(session => [() => prepared.Add(session.ModeId)], queue.Schedule);
        var warmup = new ActiveGameModeState(mode, GameModeLifecycleState.Warmup, 20, 0) { MatchId = "match" };

        warmer.Tick(MenuWarmupSession.Resolve(warmup with { Lifecycle = GameModeLifecycleState.Lobby }, null, null), 0);
        warmer.Tick(MenuWarmupSession.Resolve(warmup with { MatchId = null }, null, null), 1);
        Assert.Empty(queue.Pending);

        var session = MenuWarmupSession.Resolve(warmup, null, null);
        warmer.Tick(session, 2);
        warmer.Tick(session, 2.1);
        Assert.Empty(queue.Pending);
        warmer.Tick(session, 2.25);
        queue.FinishOne();
        warmer.Tick(session, 3);
        Assert.Equal(mode, Assert.Single(prepared));
        Assert.Empty(queue.Pending);
    }

    [Theory]
    [InlineData("deathmatch")]
    [InlineData("warmup")]
    public void Running_waiting_modes_prepare_without_a_formal_match(string mode)
    {
        var state = new ActiveGameModeState(null, GameModeLifecycleState.Lobby, 20, 0);
        Assert.Null(MenuWarmupSession.Resolve(state, null, null));
        Assert.Equal(new MenuWarmupSession(mode, null), MenuWarmupSession.Resolve(state, mode, null));
        Assert.Null(MenuWarmupSession.Resolve(state with { Lifecycle = GameModeLifecycleState.Live }, mode, null));
    }

    [Fact]
    public void Hosted_authority_only_prepares_the_hosted_match_and_never_uses_stale_local_state()
    {
        var staleLocal = new ActiveGameModeState("duel", GameModeLifecycleState.Warmup, 20, 2) { MatchId = "stale" };
        var hosted = new HostedView();
        Assert.Null(MenuWarmupSession.Resolve(staleLocal, "deathmatch", hosted));
        hosted.ActiveWarmup = new MatchWarmup("hosted", "ability");
        Assert.Equal(new MenuWarmupSession("ability", "hosted"), MenuWarmupSession.Resolve(staleLocal, "deathmatch", hosted));
        hosted.ActiveWarmup = null;
        Assert.Null(MenuWarmupSession.Resolve(staleLocal, "deathmatch", hosted));
    }

    [Fact]
    public void Changing_mode_or_ending_warmup_discards_queued_work_without_overlapping_the_next_mode()
    {
        var queue = new ControlledQueue();
        var ran = new List<string>();
        var warmer = new ModeMenuWarmup(session => [() => ran.Add(session.ModeId), () => ran.Add("second")], queue.Schedule);
        var duel = new MenuWarmupSession("duel", "match-a");
        var rush = new MenuWarmupSession("rush", "match-b");

        warmer.Tick(duel, 0);
        warmer.Tick(duel, 1);
        warmer.Tick(rush, 2);
        warmer.Tick(rush, 3);
        Assert.Single(queue.Pending);
        queue.FinishOne();
        Assert.Empty(ran);

        warmer.Tick(rush, 4);
        queue.FinishOne();
        Assert.Equal("rush", Assert.Single(ran));
        warmer.Tick(rush, 5);
        warmer.Tick(null, 6);
        queue.FinishOne();
        Assert.Equal("rush", Assert.Single(ran));
        Assert.Empty(queue.Pending);
    }

    [Fact]
    public void A_failed_preview_does_not_block_common_preparation_or_retry_each_tick()
    {
        var queue = new ControlledQueue();
        var failures = new List<Exception>();
        var commonRan = false;
        var warmer = new ModeMenuWarmup(_ => [() => commonRan = true], queue.Schedule, failures.Add);
        static RandomPlayerView? FailingPreview() => throw new InvalidOperationException("preview unavailable");
        var session = new MenuWarmupSession("random", "game");

        warmer.Tick(session, 0, FailingPreview);
        for (var i = 1; i <= 5; i++)
        {
            warmer.Tick(session, i, FailingPreview);
            queue.FinishOne();
        }
        warmer.Tick(session, 6, FailingPreview);
        Assert.True(commonRan);
        Assert.Equal("preview unavailable", Assert.Single(failures).Message);
        Assert.Empty(queue.Pending);
    }

    [Theory]
    [InlineData("ability", "formal", 6)]
    [InlineData("random", "formal", 7)]
    [InlineData("chaos", "formal", 6)]
    [InlineData("rush", "formal", 4)]
    [InlineData("competitive", "formal", 4)]
    [InlineData("duel", "formal", 4)]
    [InlineData("infection", "formal", 5)]
    [InlineData("deathmatch", null, 4)]
    public async Task Production_steps_prepare_real_callbacks_and_help_without_running_the_engine(string mode, string? match, int expected)
    {
        var steps = CaorenCupInGameMenuPlugin.BuildCommonWarmupSteps(new(mode, match),
            CommandHelpCatalog.LoadPlayer(), CommandHelpCatalog.Load());
        Assert.Equal(expected, steps.Count);
        foreach (var step in steps) await Task.Run(step);
    }

    private sealed class HostedView : ICaorenCupHostedMatchAdministration
    {
        public bool ControlsMatch => true;
        public MatchWarmup? ActiveWarmup { get; set; }
        public MatchAdminState ReadMatchAdminState() => throw new NotSupportedException();
        public GameModeResult ApplyMatchAdminAction(MatchAdminRequest request) => throw new NotSupportedException();
    }

    internal sealed class ControlledQueue
    {
        internal Queue<Action> Pending { get; } = new();

        internal Task Schedule(Action action)
        {
            var completion = new TaskCompletionSource();
            Pending.Enqueue(() =>
            {
                try
                {
                    action();
                    completion.SetResult();
                }
                catch (Exception error)
                {
                    completion.SetException(error);
                }
            });
            return completion.Task;
        }

        internal void FinishOne() => Pending.Dequeue()();
    }
}
