using System.Runtime.CompilerServices;
using CaorenCup.Contracts;
using CaorenCup.Core;
using CaorenCup.Features;
using CaorenDuel;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

[Collection("Game mode state")]
public sealed class DuelPreparationTests : IDisposable
{
    private readonly DuelGameSession _session = new();
    private readonly List<DuelParticipant> _players = [new("1", "A", DuelTeam.Terrorist)];
    private readonly WaitingMode _deathmatch = new("deathmatch");
    private readonly WaitingMode _warmup = new("warmup");
    private readonly DuelGameModeProvider _duel;
    private readonly GameModeRuntime _runtime;
    private readonly CaorenCupCorePlugin _core;
    private readonly List<Action> _timers = [];
    private readonly Queue<Action> _afterPreset = new();
    private string _map = "de_dust2";
    private GameModeRuntimeContext? _context;
    private bool _restoreBlocked;

    public DuelPreparationTests()
    {
        CaorenCupPracticeState.EnterSleep();
        _duel = new DuelGameModeProvider(
            () => _session.CanStart(_players, out var error) ? GameModeResult.Ok("ready") : GameModeResult.Fail(error),
            context => { _context = context; return GameModeResult.Ok("warming"); },
            _ => _session.TryStart(_players, out var error) ? GameModeResult.Ok("live") : GameModeResult.Fail(error),
            () =>
            {
                if (_restoreBlocked) return GameModeResult.Fail("restoring");
                _session.Clear();
                return GameModeResult.Ok("restored");
            },
            (_, _, _) => { });
        _runtime = new GameModeRuntime(new ManagedCvarScope(), (_, callback) => _timers.Add(callback),
            _ => { }, () => _map, _ => { }) { AfterNativePreset = _afterPreset.Enqueue };
        // The plugin constructor registers native listeners. Exercise only its managed admin routes.
        _core = (CaorenCupCorePlugin)RuntimeHelpers.GetUninitializedObject(typeof(CaorenCupCorePlugin));
        typeof(CaorenCupCorePlugin).GetProperty(nameof(_core.GameModes))!.SetValue(_core, _runtime);
        CaorenCupGameModeRegistry.Register(_deathmatch);
        CaorenCupGameModeRegistry.Register(_warmup);
        CaorenCupGameModeRegistry.Register(_duel);
        _runtime.StartDefaultWaitingMode();
        Assert.True(_runtime.SelectMode("duel").Success);
    }

    [Fact]
    public void Changing_map_and_rounds_then_starting_early_keeps_the_selection_and_waiting_activity()
    {
        _map = "5e_aim_akm4";
        _runtime.ReapplyWaitingModeAfterMapChange();
        Assert.True(_session.TryUpdateConfig(new DuelGameConfig(0, 16, 0), out _));
        var selected = _runtime.State;
        var rejected = _core.ApplyMatchAdminAction(new(MatchAdminAction.Start));
        Assert.False(rejected.Success);
        Assert.Contains("T 和 CT", rejected.Message);
        Assert.Contains("/duel start", rejected.Message);
        Assert.Equal(selected, _runtime.State);
        Assert.Equal("deathmatch", _runtime.RunningWaitingMode?.Id);
        Assert.Equal(0, _deathmatch.StopCount);
        Assert.Empty(_timers);
        Assert.False(_runtime.IsLocalMatchActive);

        _players.Add(new("2", "B", DuelTeam.CounterTerrorist));
        Assert.True(_core.StartNamedMode("duel", 1).Success);
        Assert.False(_core.ApplyMatchAdminAction(new(MatchAdminAction.Start)).Success);
        _afterPreset.Dequeue()();
        Assert.Single(_timers)();
        Assert.Equal(GameModeLifecycleState.Live, _runtime.State.Lifecycle);
        Assert.Equal(16, _session.Config.TotalRounds);
        Assert.Equal(DuelGameStage.Rifle, _session.CurrentStage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Losing_a_side_during_warmup_allows_retry_only_after_cleanup(bool delayedRestore)
    {
        var opponent = new DuelParticipant("2", "B", DuelTeam.CounterTerrorist);
        _players.Add(opponent);
        Assert.True(_session.TryUpdateConfig(new DuelGameConfig(1, 2, 3), out _));
        Assert.True(_runtime.Start().Success);
        _afterPreset.Dequeue()();
        var oldId = _runtime.State.MatchId;
        _players.Remove(opponent);
        _restoreBlocked = delayedRestore;
        _timers[0]();
        if (delayedRestore)
        {
            Assert.True(_runtime.CleanupPending);
            Assert.False(_runtime.Start().Success);
            _restoreBlocked = false;
            _context!.RequestStop!();
        }
        AssertReadyToRetry();
        _players.Add(opponent);
        Assert.True(_runtime.Start().Success);
        Assert.NotEqual(oldId, _runtime.State.MatchId);
        _afterPreset.Dequeue()();
        _timers[0]();
        Assert.Equal(GameModeLifecycleState.Warmup, _runtime.State.Lifecycle);
        _timers[1]();
        Assert.Equal(GameModeLifecycleState.Live, _runtime.State.Lifecycle);
        Assert.Equal(6, _session.Config.TotalRounds);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Map_change_cancels_only_that_attempt_but_explicit_stop_exits_duel(bool warmupStarted)
    {
        _players.Add(new("2", "B", DuelTeam.CounterTerrorist));
        Assert.True(_runtime.Start().Success);
        if (warmupStarted) _afterPreset.Dequeue()();
        _map = "5e_aim_akm4";
        var oldContext = _context!;
        if (warmupStarted) oldContext.RequestStop!();
        else _afterPreset.Dequeue()();
        AssertReadyToRetry();
        Assert.True(_runtime.Start().Success);
        _afterPreset.Dequeue()();
        if (warmupStarted) Assert.False(oldContext.RequestStop!().Success);
        Assert.True(_runtime.Stop().Success);
        Assert.Null(_runtime.State.ModeId);
        Assert.False(_runtime.Start().Success);
    }

    [Fact]
    public void Duel_alias_never_starts_another_mode_or_a_hosted_match()
    {
        _players.Add(new("2", "B", DuelTeam.CounterTerrorist));
        Assert.False(_core.StartNamedMode("duel", 2).Success);
        Assert.False(_core.StartNamedMode("chaos", 1).Success);
        var hosted = new HostedMatch();
        CaorenCupMatchAdministration.PublishHosted(hosted);
        try { Assert.False(_core.StartNamedMode("duel", 1).Success); }
        finally { CaorenCupMatchAdministration.WithdrawHosted(hosted); }
        Assert.True(_runtime.SelectMode("deathmatch").Success);
        Assert.False(_core.StartNamedMode("duel", 1).Success);
        Assert.Empty(_timers);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Stop_in_preparation_cancels_selection_even_without_the_warmup_plugin(bool hasWarmup)
    {
        if (!hasWarmup) CaorenCupGameModeRegistry.Unregister(_warmup);
        var menu = _core.ReadMatchAdminState();
        Assert.True(menu.CanStop);
        Assert.True(_core.ApplyMatchAdminAction(new(MatchAdminAction.Stop, menu.Stamp)).Success);
        Assert.Null(_runtime.State.ModeId);
        Assert.False(_core.ReadMatchAdminState().CanStart);
    }

    [Fact]
    public void Explicitly_switching_modes_discards_the_pending_duel()
    {
        Assert.False(_runtime.Start().Success);
        Assert.True(_runtime.SelectMode("warmup").Success);
        Assert.Null(_runtime.State.ModeId);
        Assert.False(_runtime.Start().Success);
    }

    private void AssertReadyToRetry()
    {
        Assert.Equal("duel", _runtime.State.ModeId);
        Assert.Equal(GameModeLifecycleState.Lobby, _runtime.State.Lifecycle);
        Assert.Null(_runtime.State.MatchId);
        Assert.False(_runtime.IsLocalMatchActive);
        Assert.Equal("warmup", _runtime.RunningWaitingMode?.Id);
    }

    public void Dispose()
    {
        _restoreBlocked = false;
        _runtime.Dispose();
        CaorenCupGameModeRegistry.Unregister(_duel);
        CaorenCupGameModeRegistry.Unregister(_deathmatch);
        CaorenCupGameModeRegistry.Unregister(_warmup);
    }

    private sealed class HostedMatch : ICaorenCupHostedMatchAdministration
    {
        public bool ControlsMatch => true;
        public MatchAdminState ReadMatchAdminState() => throw new NotSupportedException();
        public GameModeResult ApplyMatchAdminAction(MatchAdminRequest request) => throw new NotSupportedException();
    }

    private sealed class WaitingMode(string id) : ICaorenCupWaitingModeProvider
    {
        public int StopCount { get; private set; }
        public GameModeDescriptor Descriptor { get; } = new(id, id, id, [], null, 0, []) { WaitingOnly = true };
        public GameModeResult ValidateStart(GameModeStartRequest request, GameModeRuntimeContext context) => GameModeResult.Ok("ready");
        public GameModeResult OnWarmupStarted(GameModeRuntimeContext context) => throw new NotSupportedException();
        public GameModeResult OnLiveStarted(GameModeRuntimeContext context) => GameModeResult.Ok("waiting");
        public GameModeResult OnStopped(GameModeRuntimeContext context)
        {
            StopCount++;
            return GameModeResult.Ok("stopped");
        }
    }
}
