using System.Text.Json;
using CaotaiCup.Contracts;
using CaotaiCup.Core;
using CaotaiCup.Features;
using CaotaiCup.Contracts.MatchRuntime;
using CaotaiCupPlugin.MatchRuntime;
using CaotaiCupPlugin.Practice;
using Xunit;

namespace CaotaiCupPlugin.Tests;

[CollectionDefinition("Match authority", DisableParallelization = true)]
public sealed class MatchAuthorityCollection;

[Collection("Match authority")]
public sealed class MatchCleanupAuthorityTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Map_end_invalidates_lineups_and_holds_practice_authority_until_settings_are_restored(bool hosted)
    {
        var fail = true;
        var commands = new List<string>();
        void Execute(string command)
        {
            if (fail && command == "bot_crouch 0") throw new InvalidOperationException();
            commands.Add(command);
        }
        var practice = new PracticeRuntime((_, fallback) => fallback, Execute);
        using var core = new GameModeRuntime(new ManagedCvarScope(), (_, _) => { }, Execute, () => "de_mirage", _ => { });
        core.Layers.Load = file => ModeCvarLayers.ReadConfig("unused-test-directory", file);
        var type = typeof(global::CaotaiCupPlugin.CaotaiCupPlugin);
        var bridge = (global::CaotaiCupPlugin.CaotaiCupPlugin)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type);
        var owner = new object();
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        type.GetField("_practiceRuntime", flags)!.SetValue(bridge, practice);
        type.GetField("_practiceAuthorityOwner", flags)!.SetValue(bridge, owner);
        Assert.True(CaotaiCupMatchAuthority.TryAcquire(owner));
        try
        {
            if (hosted) type.GetField("_practiceModes", flags)!.SetValue(bridge, core);
            Assert.True(practice.Start("de_mirage", false, () => hosted && core.ApplyHostedPreset("practice")).Ok);
            CaotaiCupPracticeState.EnterPractice();
            Assert.Contains("sv_showimpacts 1", commands);
            commands.Clear();
            core.OnMapEnd();
            Assert.True(practice.AddBot(true).Ok);
            bridge.StopPracticeOnMapEnd();
            Assert.True(practice.PendingCleanup);
            Assert.Null(practice.Session);
            Assert.True(CaotaiCupPracticeState.IsPracticeActive);
            Assert.True(CaotaiCupMatchAuthority.IsOwnedBy(owner));
            fail = false;
            bridge.StopPracticeOnMapEnd();
            bridge.StopPracticeOnMapEnd();
            Assert.False(CaotaiCupPracticeState.IsPracticeActive);
            Assert.False(CaotaiCupMatchAuthority.IsOwned);
            Assert.Null(practice.MapName);
            Assert.Single(commands, command => command == "bot_crouch 0");
            Assert.Single(commands, command => command == "sv_showimpacts 0");
        }
        finally
        {
            CaotaiCupPracticeState.EnterSleep();
            CaotaiCupMatchAuthority.Release(owner);
        }
    }

    [Fact]
    public void Completed_match_retains_authority_until_explicit_cleanup_succeeds()
    {
        var host = new FailingRestoreHost();
        var clock = new TestClock();
        var adapter = new FormalMatchRuntime(host, clock, useServerAuthority: true);
        var load = JsonSerializer.SerializeToElement(new {
            action = "load", matchId = "cleanup", revision = 1, mapName = "de_mirage",
            teamAName = "A", teamBName = "B", teamAInitialSide = "CT",
            seats = new[] {
                new { seatId = "a", roster = "A", steamId = "76561198000000001", name = "A", isCaptain = true },
                new { seatId = "b", roster = "B", steamId = "76561198000000002", name = "B", isCaptain = true },
            },
        });
        using var core = new CoreFixture();
        core.AssertCanStart();
        Assert.Equal("CONTROLLER_CONFLICT", adapter.ApplyWebCommand(load, true, "caoren").Code);
        core.Stop();

        try
        {
            Assert.True(adapter.ApplyWebCommand(load, true, "caoren").Ok);
            Assert.True(CaotaiCupMatchAuthority.IsOwnedBy(adapter));
            core.AssertBlocked();
            Apply(adapter, "begin_warmup");
            clock.Now = clock.Now.AddSeconds(GameModeDefaults.WarmupSeconds);
            Apply(adapter, "begin_ready_check");
            Apply(adapter, "begin_going_live");

            MatchRoundResult? result = null;
            for (var round = 0; round < 13; round++)
            {
                if (adapter.Snapshot.SideSwapPending) Apply(adapter, "confirm_side_swap");
                Assert.True(adapter.OnNativeRoundStart(false).Ok);
                result = adapter.OnNativeRoundEnd(adapter.Snapshot.TeamAEngineSide);
            }
            Assert.True(result!.MatchFinished);
            Assert.Equal(MatchStage.Completed, adapter.Snapshot.Stage);
            Assert.False(adapter.IsActive);
            Assert.True(adapter.PendingCleanup);
            Assert.True(CaotaiCupMatchAuthority.IsOwnedBy(adapter));
            core.AssertBlocked();
            Assert.Equal("CVAR_RESTORE_PENDING", adapter.ApplyWebCommand(load, true, "caoren").Code);
            Assert.Equal("CVAR_RESTORE_PENDING", adapter.Cleanup("retry still fails").Code);
            Assert.True(CaotaiCupMatchAuthority.IsOwnedBy(adapter));
            core.AssertBlocked();

            host.RestoreSucceeds = true;
            Assert.True(adapter.Cleanup("administrator retry").Ok);
            Assert.Equal(MatchStage.Completed, adapter.Snapshot.Stage);
            Assert.False(adapter.PendingCleanup);
            Assert.False(CaotaiCupMatchAuthority.IsOwnedBy(adapter));
            core.AssertCanStart();
            var attempts = host.RestoreAttempts;
            Assert.True(adapter.Cleanup("late cleanup").Ok);
            Assert.Equal(attempts, host.RestoreAttempts);
        }
        finally { CaotaiCupMatchAuthority.Release(adapter); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Practice_failure_keeps_authority_until_stop_retry_restores_all_cvars(bool failStart)
    {
        var failRestore = true;
        var practice = new PracticeRuntime((_, fallback) => fallback, command => {
            if ((failStart && command == "mp_warmup_end") || (failRestore && command == "sv_cheats 0"))
                throw new InvalidOperationException("injected host failure");
        });
        using var core = new CoreFixture();
        var owner = new object();
        Assert.True(CaotaiCupMatchAuthority.TryAcquire(owner));
        try
        {
            var started = practice.Start("de_mirage", false);
            Assert.Equal(!failStart, started.Ok);
            if (!failStart) Assert.Equal("CVAR_RESTORE_PENDING", practice.Stop().Code);
            Assert.Equal(PracticeStage.PendingCleanup, practice.Stage);
            Assert.True(practice.PendingCleanup);
            Assert.False(MatchRuntimeOwnership.TryReleaseIfIdle(owner, false, practice.RequiresAuthority));
            core.AssertBlocked();
            Assert.Equal("PRACTICE_BUSY", practice.Start("de_mirage", false).Code);
            Assert.Equal("CVAR_RESTORE_PENDING", practice.Stop().Code);
            Assert.False(MatchRuntimeOwnership.TryReleaseIfIdle(owner, false, practice.RequiresAuthority));
            core.AssertBlocked();

            failRestore = false;
            Assert.True(practice.Stop().Ok);
            Assert.Equal(PracticeStage.Inactive, practice.Stage);
            Assert.False(practice.PendingCleanup);
            Assert.True(MatchRuntimeOwnership.TryReleaseIfIdle(owner, false, practice.RequiresAuthority));
            core.AssertCanStart();
        }
        finally { CaotaiCupMatchAuthority.Release(owner); }
    }

    private static void Apply(FormalMatchRuntime adapter, string action) =>
        Assert.True(adapter.ApplyWebCommand(JsonSerializer.SerializeToElement(new {
            action, matchId = adapter.Snapshot.MatchId, revision = adapter.Snapshot.Revision,
            runtimeEpoch = adapter.Snapshot.RuntimeEpoch, force = true, abilitySyncConfirmed = true,
        }), true, "caoren").Ok);

    private sealed class CoreFixture : IDisposable
    {
        private readonly Provider _provider = new();
        private readonly List<string> _commands = [];
        private readonly GameModeRuntime _core;
        public CoreFixture()
        {
            CaotaiCupGameModeRegistry.Register(_provider);
            _core = new GameModeRuntime(new ManagedCvarScope(), (_, _) => {}, _commands.Add, () => "de_mirage", _ => {});
            Assert.True(_core.SelectMode(_provider.Descriptor.Id).Success);
        }
        public void AssertBlocked()
        {
            Assert.False(_core.Start().Success);
            Assert.False(_core.Stop().Success);
            Assert.Empty(_commands);
        }
        public void AssertCanStart()
        {
            Assert.True(_core.Start().Success);
            Assert.Contains("mp_warmup_start", _commands);
        }
        public void Stop()
        {
            Assert.True(_core.Stop().Success);
            _commands.Clear();
        }
        public void Dispose()
        {
            _core.Dispose();
            CaotaiCupGameModeRegistry.Unregister(_provider);
        }
    }

    private sealed class Provider : ICaotaiCupGameModeProvider
    {
        public GameModeDescriptor Descriptor { get; } = new("cleanup-test", "Cleanup", "Test", [], null, 15, []);
        public GameModeResult ValidateStart(GameModeStartRequest request, GameModeRuntimeContext context) => GameModeResult.Ok("ok");
        public GameModeResult OnWarmupStarted(GameModeRuntimeContext context) => GameModeResult.Ok("ok");
        public GameModeResult OnLiveStarted(GameModeRuntimeContext context) => GameModeResult.Ok("ok");
        public GameModeResult OnStopped(GameModeRuntimeContext context) => GameModeResult.Ok("ok");
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FailingRestoreHost : IMatchRuntimeHost
    {
        public bool RestoreSucceeds { get; set; }
        public int RestoreAttempts { get; private set; }
        public IReadOnlyList<string> DemoSegments => [];
        public void ApplyFormalMatchConfig() {}
        public void ExecuteGoingLive() {}
        public void SwapSides() {}
        public void StartDemo(MatchDefinition definition) {}
        public void PauseMatch() {}
        public void UnpauseMatch() {}
        public bool RestoreFormalMatchConfig() { RestoreAttempts++; return RestoreSucceeds; }
        public string ReadCvar(string name, string fallback) => fallback;
        public void Execute(string command) {}
        public void Pause() {}
        public void RestoreValveBackup(string fileName) {}
        public void StopDemo() {}
        public void StartDemo(string fileName) {}
    }
}
