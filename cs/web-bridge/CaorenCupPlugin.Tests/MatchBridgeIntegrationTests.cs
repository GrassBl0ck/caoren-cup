using System.Text.Json;
using System.Reflection;
using CaorenCup.Contracts.MatchRuntime;
using CaorenCup.Core;
using CaorenCupPlugin.MatchRuntime;
using CaorenCupPlugin.Practice;
using Xunit;

namespace CaorenCupPlugin.Tests;

public sealed class MatchBridgeIntegrationTests
{
    [Fact]
    public void Runtime_load_requires_feature_flag_and_caoren_controller()
    {
        var host = new FakeMatchRuntimeHost();
        var adapter = new FormalMatchRuntime(host);
        var payload = LoadPayload();

        var disabled = adapter.ApplyWebCommand(payload, featureEnabled: false, matchController: "caoren");
        var unknownController = adapter.ApplyWebCommand(payload, featureEnabled: true, matchController: "unknown");
        var caoren = adapter.ApplyWebCommand(payload, featureEnabled: true, matchController: "caoren");

        Assert.Equal("FEATURE_DISABLED", disabled.Code);
        Assert.Equal("CONTROLLER_CONFLICT", unknownController.Code);
        Assert.True(caoren.Ok);
        Assert.Equal(MatchStage.Staging, adapter.Snapshot.Stage);
    }

    [Fact]
    public void Formal_combat_stays_queued_until_the_same_batch_is_acknowledged()
    {
        var runtime = CreateGoingLiveAdapter();
        Assert.True(runtime.OnNativeRoundStart(isWarmup: false).Ok);
        var options = global::CaorenCupPlugin.CaorenCupPlugin.CreatePluginJsonOptions();
        var first = MatchRuntimeTelemetry.AttachRoundIdentity(new { damage = 35 }, runtime.Snapshot, options);
        Assert.True(runtime.RecordCombatEvent("player_hurt", first));

        var batch = runtime.ReadCombatBatch()!;
        Assert.Single(batch.Events);
        Assert.Equal(batch.Through, runtime.ReadCombatBatch()!.Through); // No acknowledgement after a disconnected heartbeat.
        var second = MatchRuntimeTelemetry.AttachRoundIdentity(new { damage = 17 }, runtime.Snapshot, options);
        Assert.True(runtime.RecordCombatEvent("player_hurt", second));
        runtime.AcknowledgeCombatBatch(batch, batch.Through + 1);
        Assert.Equal(2, runtime.ReadCombatBatch()!.Events.Count);

        runtime.AcknowledgeCombatBatch(batch, batch.Through);
        Assert.True(JsonElement.DeepEquals(second, Assert.Single(runtime.ReadCombatBatch()!.Events).Payload));
        Assert.True(runtime.Cleanup("restart match").Ok);
        Assert.True(runtime.ApplyWebCommand(LoadPayload(), true, "caoren").Ok);
        var restarted = runtime.ReadCombatBatch()!;
        Assert.True(restarted.RuntimeEpoch > batch.RuntimeEpoch);
        Assert.Empty(restarted.Events);
    }

    [Fact]
    public void Warmup_round_start_never_promotes_staging_or_ready_check_to_live()
    {
        var adapter = CreateLoadedAdapter(out var time);
        Apply(adapter, "begin_warmup");
        time.Now = time.Now.AddSeconds(20);
        Apply(adapter, "begin_ready_check");

        var result = adapter.OnNativeRoundStart(isWarmup: true);

        Assert.False(result.Ok);
        Assert.Equal("WARMUP_IGNORED", result.Code);
        Assert.Equal(MatchStage.ReadyCheck, adapter.Snapshot.Stage);
        Assert.Null(adapter.Snapshot.CurrentRoundKey);
    }

    [Fact]
    public void Menu_warmup_is_exposed_only_during_the_hosted_warmup()
    {
        var adapter = CreateLoadedAdapter(out var time);
        Assert.Null(global::CaorenCupPlugin.CaorenCupPlugin.ReadHostedWarmup(adapter, "competitive"));
        Apply(adapter, "begin_warmup");

        var warmup = global::CaorenCupPlugin.CaorenCupPlugin.ReadHostedWarmup(adapter, "ability");
        Assert.Equal("match-bridge", warmup?.MatchId);
        Assert.Equal("competitive", warmup?.ModeId);

        time.Now = time.Now.AddSeconds(20);
        Assert.True(adapter.TryFinishWarmup());
        Assert.Null(global::CaorenCupPlugin.CaorenCupPlugin.ReadHostedWarmup(adapter, "competitive"));
    }

    [Fact]
    public void Timed_warmup_does_not_allow_ready_check_before_deadline()
    {
        var time = new AdjustableTimeProvider();
        var adapter = new FormalMatchRuntime(new FakeMatchRuntimeHost(), time);
        Assert.True(adapter.ApplyWebCommand(LoadPayload(), true, "caoren").Ok);
        Assert.True(ApplyPayload(adapter, "begin_warmup", new { warmupSeconds = 12 }).Ok);

        Assert.False(adapter.TryFinishWarmup());
        Assert.Equal("WARMUP_IN_PROGRESS", adapter.ApplyWebCommand(CommandPayload("begin_ready_check"), true, "caoren").Code);
        time.Now = time.Now.AddSeconds(12);
        Assert.True(adapter.TryFinishWarmup());
        Assert.Equal(MatchStage.ReadyCheck, adapter.Snapshot.Stage);
        Assert.Null(adapter.HeartbeatSnapshot.WarmupEndsAtUnixMs);
        Assert.False(adapter.TryFinishWarmup());
    }

    [Fact]
    public void Default_warmup_runs_twenty_seconds_and_reports_failed_configuration_without_starting()
    {
        var host = new FakeMatchRuntimeHost { WarmupError = "配置未生效" };
        var adapter = CreateLoadedAdapter(out var time, host);
        Apply(adapter, "begin_warmup");
        Assert.Equal(time.Now.AddSeconds(20).ToUnixTimeMilliseconds(), adapter.HeartbeatSnapshot.WarmupEndsAtUnixMs);
        time.Now = time.Now.AddSeconds(19);
        Assert.False(adapter.TryFinishWarmup());
        Assert.Empty(host.WarmupFailures);
        time.Now = time.Now.AddSeconds(1);
        Assert.True(adapter.TryFinishWarmup());
        Assert.Equal(MatchStage.Aborted, adapter.Snapshot.Stage);
        Assert.Equal("配置未生效", Assert.Single(host.WarmupFailures));
        Assert.DoesNotContain("going-live", host.Log);
        Assert.False(adapter.TryFinishWarmup());
    }

    [Fact]
    public void Recovery_keeps_warmup_deadline_ready_intent_and_event_sequence()
    {
        var clock = new AdjustableTimeProvider();
        var original = new FormalMatchRuntime(new FakeMatchRuntimeHost(), clock);
        Assert.True(original.ApplyWebCommand(LoadPayload(), true, "caoren").Ok);
        Assert.True(ApplyPayload(original, "begin_warmup", new { warmupSeconds = 30 }).Ok);
        Assert.True(ApplyPayload(original, "set_ready_from_web", new { steamId = "76561198100000001", ready = true }).Ok);
        var saved = original.HeartbeatSnapshot;
        clock.Now = clock.Now.AddSeconds(10);
        var host = new FakeMatchRuntimeHost();
        var recovered = new FormalMatchRuntime(host, clock);
        Assert.True(recovered.RecoverFromWeb(LoadPayload(), saved).Ok);
        Assert.Equal(saved.WarmupEndsAtUnixMs, recovered.HeartbeatSnapshot.WarmupEndsAtUnixMs);
        var confirmed = Assert.Single(recovered.HeartbeatSnapshot.ReadySeats!, seat => seat.Confirmed);
        Assert.False(confirmed.Connected);
        Assert.False(recovered.TryFinishWarmup());
        Assert.Empty(host.DemoSegments);
        Assert.DoesNotContain("pause-match", host.Log);

        clock.Now = clock.Now.AddSeconds(20);
        Assert.True(recovered.TryFinishWarmup());
        Assert.Equal(saved.LastEventSequence + 1, Assert.Single(recovered.Events).Sequence);
    }

    [Fact]
    public void Only_the_original_warmup_window_can_prepare_after_recovery()
    {
        var clock = new AdjustableTimeProvider();
        var original = new FormalMatchRuntime(new FakeMatchRuntimeHost(), clock);
        Assert.True(original.ApplyWebCommand(LoadPayload(), true, "caoren").Ok);
        Assert.Null(original.PreparationWindow);
        Assert.True(ApplyPayload(original, "begin_warmup", new { warmupSeconds = 20 }).Ok);
        var window = original.PreparationWindow;
        Assert.Equal("competitive", window?.ModeId);
        var saved = original.HeartbeatSnapshot;
        clock.Now = clock.Now.AddSeconds(17);
        var restored = new FormalMatchRuntime(new FakeMatchRuntimeHost(), clock);
        Assert.True(restored.RecoverFromWeb(LoadPayload(), saved).Ok);
        Assert.Equal(window, restored.PreparationWindow);
        clock.Now = clock.Now.AddSeconds(2);
        Assert.Null(restored.PreparationWindow);
        clock.Now = clock.Now.AddSeconds(1);
        Assert.True(restored.TryFinishWarmup());
        Assert.Null(restored.PreparationWindow);
    }

    private sealed class AdjustableTimeProvider : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.Parse("2026-11-20T08:00:00Z");
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void Going_live_native_round_start_emits_explicit_match_start_and_opens_round()
    {
        var adapter = CreateGoingLiveAdapter();

        var result = adapter.OnNativeRoundStart(isWarmup: false);

        Assert.True(result.Ok);
        Assert.Equal(MatchStage.FirstHalf, adapter.Snapshot.Stage);
        Assert.Equal("match-bridge:1:round-1", adapter.Snapshot.CurrentRoundKey);
        Assert.Single(adapter.DemoSegments);
        Assert.Contains(adapter.Events, item => item.Type == "match_started");
        Assert.Contains(adapter.Events, item => item.Type == "round_started");
    }

    [Fact]
    public void Pregame_addition_amends_the_roster_once_and_stops_at_live_start()
    {
        var adapter = CreateLoadedAdapter();
        var seat = new { seatId = "extra", steamId = "76561198200000009", roster = "B", name = "Late" };
        Assert.True(ApplyPayload(adapter, "add_pregame_seat", seat).Ok);
        Assert.False(ApplyPayload(adapter, "add_pregame_seat", seat).Ok);
        Assert.Equal("extra", Assert.Single(adapter.Events).AddedSeat?.SeatId);
        Assert.Contains(adapter.CurrentRosterAssignments, assignment => assignment.SteamId == seat.steamId);
        Assert.False(adapter.CanAutomaticallyStart(abilitySyncConfirmed: true));

        var live = CreateGoingLiveAdapter();
        Assert.True(live.OnNativeRoundStart(isWarmup: false).Ok);
        Assert.Equal("INVALID_STAGE", ApplyPayload(live, "add_pregame_seat", seat).Code);
    }

    [Fact]
    public void Native_restore_waits_for_the_target_round_before_advancing_the_timeline()
    {
        var host = new FakeMatchRuntimeHost { WaitForEngineRestore = true };
        var adapter = CreateGoingLiveAdapter(host);
        Assert.True(adapter.OnNativeRoundStart(isWarmup: false, engineRound: 1).Ok);
        Assert.True(adapter.OnNativeRoundEnd(EngineSide.CounterTerrorist).Ok);
        Assert.True(adapter.OnNativeRoundStart(isWarmup: false, engineRound: 2).Ok);

        var result = ApplyPayload(adapter, "restore", new { targetRound = 1 });
        Assert.Equal("RESTORE_REQUESTED", result.Code);
        Assert.Equal(1, adapter.Snapshot.RuntimeEpoch);
        Assert.Equal(1, adapter.Snapshot.CompletedRounds);
        Assert.Equal("RESTORE_PENDING", adapter.OnNativeRoundStart(false, engineRound: 3).Code);
        Assert.Equal(1, adapter.Snapshot.RuntimeEpoch);

        Assert.Equal("ROUND_RESTORED", adapter.OnNativeRoundStart(false, engineRound: 1).Code);
        Assert.Equal(2, adapter.Snapshot.RuntimeEpoch);
        Assert.Equal(0, adapter.Snapshot.CompletedRounds);
        Assert.Equal(MatchPauseState.TechnicalPaused, adapter.Snapshot.PauseState);
        Assert.Single(adapter.RestorePoints);
    }

    [Fact]
    public void Native_round_end_maps_engine_side_to_roster_and_deduplicates()
    {
        var adapter = CreateGoingLiveAdapter();
        adapter.OnNativeRoundStart(isWarmup: false);

        var first = adapter.OnNativeRoundEnd(EngineSide.CounterTerrorist);
        var duplicate = adapter.OnNativeRoundEnd(EngineSide.CounterTerrorist);

        Assert.True(first.Ok);
        Assert.Equal(1, adapter.Snapshot.ScoreA);
        Assert.Equal(0, adapter.Snapshot.ScoreB);
        Assert.False(duplicate.Ok);
        Assert.Equal("NO_OPEN_ROUND", duplicate.Code);
        Assert.Equal(1, adapter.Snapshot.ScoreA);
    }

    [Fact]
    public void Halftime_blocks_native_rounds_until_authoritative_side_swap()
    {
        var host = new FakeMatchRuntimeHost();
        var adapter = CreateGoingLiveAdapter(host);
        for (var round = 0; round < 12; round++)
        {
            Assert.True(adapter.OnNativeRoundStart(isWarmup: false).Ok);
            Assert.True(adapter.OnNativeRoundEnd(round % 2 == 0
                ? EngineSide.CounterTerrorist
                : EngineSide.Terrorist).Ok);
        }

        var blocked = adapter.OnNativeRoundStart(isWarmup: false);
        var swapped = Apply(adapter, "confirm_side_swap");
        var next = adapter.OnNativeRoundStart(isWarmup: false);

        Assert.Equal("INVALID_STAGE", blocked.Code);
        Assert.True(swapped.Ok);
        Assert.Equal(["apply-config", "going-live", "start-demo", "swap-sides"], host.Log);
        Assert.True(next.Ok);
        Assert.Equal(EngineSide.Terrorist, adapter.Snapshot.TeamAEngineSide);
    }

    [Fact]
    public void Commands_from_an_old_runtime_epoch_are_rejected()
    {
        var adapter = CreateLoadedAdapter();
        var before = adapter.Snapshot;

        var result = adapter.ApplyWebCommand(
            CommandPayload("abort", runtimeEpoch: 99),
            featureEnabled: true,
            matchController: "caoren");

        Assert.False(result.Ok);
        Assert.Equal("IDENTITY_MISMATCH", result.Code);
        Assert.Equal(before, adapter.Snapshot);
    }

    [Fact]
    public void Expected_stage_mismatch_rejects_a_late_web_command()
    {
        var adapter = CreateLoadedAdapter();
        var payload = JsonSerializer.SerializeToElement(new
        {
            action = "begin_warmup",
            matchId = "match-bridge",
            revision = 3,
            runtimeEpoch = 1,
            expectedStage = "readyCheck",
        });

        var result = adapter.ApplyWebCommand(payload, true, "caoren");

        Assert.False(result.Ok);
        Assert.Equal("EXPECTED_STAGE_MISMATCH", result.Code);
        Assert.Equal(MatchStage.Staging, adapter.Snapshot.Stage);
    }

    [Fact]
    public void Cleanup_aborts_runtime_stops_demo_and_restores_match_cvars()
    {
        var host = new FakeMatchRuntimeHost();
        var adapter = CreateGoingLiveAdapter(host);
        adapter.OnNativeRoundStart(isWarmup: false);

        var result = adapter.Cleanup("plugin unload");

        Assert.True(result.Ok);
        Assert.Equal(MatchStage.Aborted, adapter.Snapshot.Stage);
        Assert.Equal(["apply-config", "going-live", "start-demo", "stop-demo", "restore-config"], host.Log);
    }

    [Fact]
    public void Ready_pause_and_substitute_actions_share_the_bridge_runtime_services()
    {
        var host = new FakeMatchRuntimeHost();
        var adapter = CreateLoadedAdapter(out var time, host);
        Assert.True(ApplyPayload(adapter, "observe_player", new { steamId = "76561198000000001", side = "CT", connected = true }).Ok);
        Assert.True(ApplyPayload(adapter, "observe_player", new { steamId = "76561198100000001", side = "T", connected = true }).Ok);
        Assert.True(ApplyPayload(adapter, "set_ready", new { steamId = "76561198000000001", ready = true }).Ok);
        Assert.True(ApplyPayload(adapter, "set_ready", new { steamId = "76561198100000001", ready = true }).Ok);
        Apply(adapter, "begin_warmup");
        time.Now = time.Now.AddSeconds(20);
        Apply(adapter, "begin_ready_check");

        var started = ApplyPayload(adapter, "begin_going_live", new { force = false, abilitySyncConfirmed = true });
        adapter.OnNativeRoundStart(isWarmup: false);
        var technical = ApplyPayload(adapter, "technical_pause", new { reason = "network", requestedAt = 1_000L });
        Assert.True(technical.Ok);
        Assert.Equal(MatchPauseState.TechnicalPaused, adapter.Snapshot.PauseState);
        var substitute = ApplyPayload(adapter, "substitute", new
        {
            seatId = "seat-a1",
            steamId = "76561198222222222",
            name = "替补",
            effectiveRound = 2,
        });
        var unpause = ApplyPayload(adapter, "force_unpause", new { });

        Assert.True(started.Ok);
        Assert.True(substitute.Ok);
        Assert.Contains(adapter.CurrentRosterAssignments, item =>
            item.SteamId == "76561198222222222" && item.Side == EngineSide.CounterTerrorist);
        Assert.DoesNotContain(adapter.CurrentRosterAssignments, item => item.SteamId == "76561198000000001");
        Assert.True(unpause.Ok);
        Assert.Equal(MatchPauseState.Running, adapter.Snapshot.PauseState);
        Assert.Contains("pause-match", host.Log);
        Assert.Contains("unpause-match", host.Log);
    }

    [Fact]
    public void Tactical_pause_is_rejected_before_the_match_is_live()
    {
        var adapter = CreateLoadedAdapter();

        var result = ApplyPayload(adapter, "tactical_pause", new { roster = "A", requestedAt = 1_000L });

        Assert.False(result.Ok);
        Assert.Equal("INVALID_STAGE", result.Code);
        Assert.Equal(MatchPauseState.Running, adapter.Snapshot.PauseState);
    }

    [Fact]
    public void Both_captains_stop_restores_current_round_and_creates_ability_restore_request()
    {
        var host = new FakeMatchRuntimeHost();
        var adapter = CreateGoingLiveAdapter(host);
        adapter.OnNativeRoundStart(isWarmup: false);

        Assert.Equal(RosterSide.A, adapter.CaptainRosterForSteamId("76561198000000001"));
        Assert.Null(adapter.CaptainRosterForSteamId("76561198222222222"));
        var first = ApplyPayload(adapter, "stop", new { roster = "A", requestedAt = 1_000L });
        var second = ApplyPayload(adapter, "stop", new { roster = "B", requestedAt = 1_050L });
        var ability = adapter.TakePendingAbilityRestore();

        Assert.Equal("WAITING_FOR_OTHER_CAPTAIN", first.Code);
        Assert.True(second.Ok);
        Assert.Equal("RESTORED", second.Code);
        Assert.Equal(2, adapter.Snapshot.RuntimeEpoch);
        Assert.Equal(MatchPauseState.TechnicalPaused, adapter.Snapshot.PauseState);
        Assert.Equal("round-1", ability?.CheckpointId);
        Assert.Equal(2, ability?.RuntimeEpoch);
        Assert.Equal(2, adapter.DemoSegments.Count);
        Assert.Contains(host.Log, item => item.StartsWith("restore:caoren_match-bridge_round1.txt", StringComparison.Ordinal));
    }

    [Fact]
    public void Normal_match_completion_stops_demo_and_restores_formal_cvars()
    {
        var host = new FakeMatchRuntimeHost();
        var adapter = CreateGoingLiveAdapter(host);
        for (var round = 0; round < 12; round++)
        {
            adapter.OnNativeRoundStart(isWarmup: false);
            adapter.OnNativeRoundEnd(EngineSide.CounterTerrorist);
        }
        Apply(adapter, "confirm_side_swap");
        adapter.OnNativeRoundStart(isWarmup: false);

        var finished = adapter.OnNativeRoundEnd(EngineSide.Terrorist);

        Assert.True(finished.MatchFinished);
        Assert.Equal(MatchStage.Completed, adapter.Snapshot.Stage);
        Assert.Contains("stop-demo", host.Log);
        Assert.Equal("restore-config", host.Log.Last());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Recovering_a_match_does_not_refill_spent_tactical_pauses(bool restartBridge)
    {
        var runtime = CreateGoingLiveAdapter();
        Assert.True(runtime.OnNativeRoundStart(isWarmup: false).Ok);
        var request = new { roster = "A", requestedAt = 1_000L };
        for (var i = 0; i < 4; i++)
        {
            Assert.True(ApplyPayload(runtime, "tactical_pause", request).Ok);
            Assert.True(ApplyPayload(runtime, "force_unpause", new { }).Ok);
        }
        Assert.Equal("TACTICAL_PAUSES_EXHAUSTED", ApplyPayload(runtime, "tactical_pause", request).Code);
        Assert.True(runtime.OnNativeRoundEnd(EngineSide.CounterTerrorist).Ok);
        Assert.True(runtime.OnNativeRoundStart(isWarmup: false).Ok);
        if (restartBridge)
        {
            var options = global::CaorenCupPlugin.CaorenCupPlugin.CreatePluginJsonOptions();
            var json = JsonSerializer.Serialize(runtime.HeartbeatSnapshot, options);
            var saved = JsonSerializer.Deserialize<MatchRuntimeSnapshot>(json, options)!;
            runtime = new FormalMatchRuntime(new FakeMatchRuntimeHost());
            Assert.True(runtime.RecoverFromWeb(LoadPayload(), saved).Ok);
        }
        else
        {
            Assert.True(ApplyPayload(runtime, "restore", new { targetRound = 2 }).Ok);
        }
        Assert.Equal(MatchPauseState.TechnicalPaused, runtime.Snapshot.PauseState);
        Assert.Equal("UNPAUSED", ApplyPayload(runtime, "force_unpause", new { }).Code);
        Assert.Equal("TACTICAL_PAUSES_EXHAUSTED", ApplyPayload(runtime, "tactical_pause", request).Code);
        Assert.True(ApplyPayload(runtime, "tactical_pause", new { roster = "B", requestedAt = 1_000L }).Ok);
    }

    [Fact]
    public void Fresh_bridge_recovers_web_snapshot_fail_closed_in_technical_pause()
    {
        var original = CreateGoingLiveAdapter();
        original.OnNativeRoundStart(isWarmup: false);
        original.OnNativeRoundEnd(EngineSide.CounterTerrorist);
        var saved = original.Snapshot;
        var host = new FakeMatchRuntimeHost();
        var recovered = new FormalMatchRuntime(host);

        var result = recovered.RecoverFromWeb(LoadPayload(), saved, original.RestorePoints);

        Assert.True(result.Ok);
        Assert.Equal(saved.ScoreA, recovered.Snapshot.ScoreA);
        Assert.Equal(saved.CompletedRounds, recovered.Snapshot.CompletedRounds);
        Assert.Equal(saved.RuntimeEpoch, recovered.Snapshot.RuntimeEpoch);
        Assert.Equal(saved.Stage, recovered.Snapshot.Stage);
        Assert.Equal(MatchPauseState.TechnicalPaused, recovered.Snapshot.PauseState);
        Assert.Equal(original.RestorePoints.Count, recovered.RestorePoints.Count);
        Assert.Equal(["apply-config", "pause-match", "start-demo"], host.Log);
    }

    [Fact]
    public void Recovered_restore_point_restores_persisted_bridge_player_stats()
    {
        var original = CreateGoingLiveAdapter();
        original.OnNativeRoundStart(isWarmup: false);
        original.AttachBridgeStatsCheckpoint(1, new Dictionary<string, BridgePlayerStats>
        {
            ["76561198000000001"] = new("A1", 3, 2, 1, 450),
        });
        original.OnNativeRoundEnd(EngineSide.CounterTerrorist);
        var recovered = new FormalMatchRuntime(new FakeMatchRuntimeHost());
        Assert.True(recovered.RecoverFromWeb(LoadPayload(), original.Snapshot, original.RestorePoints).Ok);

        var restored = ApplyPayload(recovered, "restore", new { targetRound = 1 });
        var stats = recovered.TakePendingBridgeStatsRestore();

        Assert.True(restored.Ok);
        Assert.Equal(new BridgePlayerStats("A1", 3, 2, 1, 450), stats?["76561198000000001"]);
    }

    [Fact]
    public void Match_runtime_web_command_is_a_blocked_match_control_transaction()
    {
        var command = new PluginCommand
        {
            Type = FormalMatchRuntime.WebCommandType,
            Payload = CommandPayload("begin_warmup"),
        };

        Assert.True(WebCommandGameThreadDispatcher.IsMatchControlPluginCommand(command));
    }

    [Fact]
    public void Active_caoren_runtime_blocks_legacy_match_mutations_but_accepts_its_own_commands()
    {
        var runtime = new PluginCommand
        {
            Type = FormalMatchRuntime.WebCommandType,
            Payload = CommandPayload("begin_warmup"),
        };
        var assignments = new PluginCommand
        {
            Type = "APPLY_TEAM_ASSIGNMENTS",
            Payload = JsonSerializer.SerializeToElement(new { }),
        };
        var restart = new PluginCommand
        {
            Type = "EXECUTE_SERVER_COMMAND",
            Payload = JsonSerializer.SerializeToElement(new { command = "mp_restartgame 1" }),
        };

        Assert.False(WebCommandGameThreadDispatcher.IsBlockedByCaorenRuntime(runtime, runtimeActive: true));
        Assert.True(WebCommandGameThreadDispatcher.IsRetiredCommand(assignments));
        Assert.True(WebCommandGameThreadDispatcher.IsBlockedByCaorenRuntime(assignments, runtimeActive: true));
        Assert.True(WebCommandGameThreadDispatcher.IsBlockedByCaorenRuntime(restart, runtimeActive: true));
        Assert.False(WebCommandGameThreadDispatcher.IsBlockedByCaorenRuntime(restart, runtimeActive: false));
    }

    [Theory]
    [InlineData("mp_backup_restore_load_file round1.txt")]
    [InlineData("tv_record match.dem")]
    [InlineData("mp_swapteams")]
    public void Runtime_only_server_commands_remain_blocked_from_the_public_web_command_policy(string command)
    {
        Assert.False(BridgeServerCommandPolicy.IsAllowed(command));
    }

    [Fact]
    public void Compatibility_registration_contains_match_and_practice_aliases_without_duplicates()
    {
        var commands = global::CaorenCupPlugin.CaorenCupPlugin.MatchCompatibilityCommandNames;

        Assert.Contains("css_ready", commands);
        Assert.Contains("css_pause", commands);
        Assert.Contains("css_stop", commands);
        Assert.Contains("css_restore", commands);
        Assert.Contains("css_prac", commands);
        Assert.Contains("css_rethrow", commands);
        Assert.Contains("css_savenade", commands);
        Assert.Contains("css_loadnade", commands);
        Assert.Equal(commands.Count, commands.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Theory]
    [InlineData("css_god")]
    [InlineData("CSS_LAST")]
    public void Only_active_practice_owns_the_argument_free_shared_alias(string name)
    {
        foreach (var stage in Enum.GetValues<PracticeStage>())
        {
            Assert.Equal(stage == PracticeStage.Active,
                global::CaorenCupPlugin.CaorenCupPlugin.OwnsSharedPracticeAlias(name, 1, stage));
            Assert.False(global::CaorenCupPlugin.CaorenCupPlugin.OwnsSharedPracticeAlias(name, 2, stage));
        }
        Assert.False(global::CaorenCupPlugin.CaorenCupPlugin.OwnsSharedPracticeAlias("god", 1, PracticeStage.Active));
        Assert.False(global::CaorenCupPlugin.CaorenCupPlugin.OwnsSharedPracticeAlias("css_goto", 1, PracticeStage.Active));
        Assert.True(PracticeCommandParser.Parse("/" + name[4..]).Ok);
    }

    [Fact]
    public void Every_registered_compatibility_command_reaches_a_parser()
    {
        foreach (var name in global::CaorenCupPlugin.CaorenCupPlugin.MatchCompatibilityCommandNames)
        {
            var args = name switch
            {
                "css_savenade" or "css_loadnade" or "css_deletenade" => " A1",
                "css_restore" => " 1",
                "css_ccmatch" => " status",
                _ => ""
            };
            var text = "." + name[4..] + args;
            Assert.True(PracticeCommandParser.Parse(text).Ok || MatchCommandParser.Parse(text).Ok, text);
        }
    }

    [Theory]
    [InlineData(PracticeStage.Active, "load", true)]
    [InlineData(PracticeStage.Starting, "begin_warmup", true)]
    [InlineData(PracticeStage.PendingCleanup, "load", true)]
    [InlineData(PracticeStage.Stopping, "begin_warmup", true)]
    [InlineData(PracticeStage.Inactive, "load", false)]
    [InlineData(PracticeStage.Stopping, "abort", false)]
    public void Practice_blocks_only_match_starting_actions(PracticeStage stage, string action, bool expected)
    {
        Assert.Equal(expected, global::CaorenCupPlugin.CaorenCupPlugin.IsPracticeBlockingMatchAction(stage, action));
    }

    [Theory]
    [InlineData("A", "CT", "CT")]
    [InlineData("B", "CT", "T")]
    [InlineData("A", "T", "T")]
    [InlineData("B", "T", "CT")]
    public void Runtime_roster_assignment_respects_initial_side(string roster, string teamAInitialSide, string expected)
    {
        Assert.Equal(expected, global::CaorenCupPlugin.CaorenCupPlugin.ResolveRuntimeAssignmentSide(roster, teamAInitialSide));
    }

    [Fact]
    public void Actual_host_demo_filename_contains_match_map_and_team_names()
    {
        var definition = new MatchDefinition(
            "match-9", 1, "de_mirage", "草一队", "草二队", EngineSide.CounterTerrorist,
            [new MatchSeat("a1", RosterSide.A, "76561198000000001", "A1", true),
             new MatchSeat("b1", RosterSide.B, "76561198100000001", "B1", true)]);

        var fileName = CounterStrikeMatchRuntimeHost.BuildDemoFileName(
            definition,
            new DateTime(2026, 8, 23, 1, 2, 3, DateTimeKind.Utc));

        Assert.Contains("match-9", fileName);
        Assert.Contains("de_mirage", fileName);
        Assert.Contains("草一队-vs-草二队", fileName);
    }

    [Fact]
    public void Formal_host_keeps_the_engine_running_past_regulation_and_leaves_side_switches_to_the_runtime()
    {
        var competitive = CounterStrikeMatchRuntimeHost.FormalMatchSettings("competitive");
        Assert.Equal("0", competitive.Single(setting => setting.Name == "mp_maxrounds").Value);
        var settings = CounterStrikeMatchRuntimeHost.FormalMatchSettings("ability").ToDictionary(setting => setting.Name);
        Assert.True(int.Parse(settings["mp_maxrounds"].Value, System.Globalization.CultureInfo.InvariantCulture) > 30);
        Assert.Equal("0", settings["mp_halftime"].Value);
        Assert.Equal("0", settings["mp_overtime_enable"].Value);
        Assert.Equal("0", settings["mp_match_can_clinch"].Value);
    }

    [Fact]
    public void Runtime_feature_is_disabled_by_default_and_heartbeat_contract_carries_controller_state()
    {
        var config = new CaorenConfig();
        var request = new PluginHeartbeatRequest
        {
            MapName = "de_mirage",
            MatchController = "caoren",
            MatchRuntime = Snapshot(),
            MatchRuntimeEvents =
            [
                new MatchEvent(1, "match_started", "match-heartbeat", 2, 4, "round-1"),
            ],
        };
        var options = global::CaorenCupPlugin.CaorenCupPlugin.CreatePluginJsonOptions();
        var json = JsonSerializer.Serialize(request, options);
        var response = JsonSerializer.Deserialize<PluginHeartbeatResponse>(json, options);

        Assert.False(config.CaorenMatchRuntimeEnabled);
        Assert.NotNull(response);
        Assert.Equal("caoren", response!.MatchController);
        Assert.Equal(MatchStage.SecondHalf, response.MatchRuntime?.Stage);
        Assert.Equal(4, response.MatchRuntime?.RuntimeEpoch);
        Assert.Contains("\"matchRuntimeEvents\"", json);
        Assert.Contains("\"sequence\":1", json);
        Assert.Contains("\"stage\":\"secondHalf\"", json);
    }

    [Theory]
    [InlineData(false, "caoren", MatchStage.FirstHalf, false)]
    [InlineData(true, "unknown", MatchStage.FirstHalf, false)]
    [InlineData(true, "caoren", MatchStage.Disabled, false)]
    [InlineData(true, "caoren", MatchStage.Completed, false)]
    [InlineData(true, "caoren", MatchStage.FirstHalf, true)]
    public void Native_round_routing_requires_enabled_caoren_active_runtime(
        bool enabled,
        string controller,
        MatchStage stage,
        bool expected)
    {
        var method = typeof(global::CaorenCupPlugin.CaorenCupPlugin).GetMethod(
            "ShouldUseCaorenMatchRuntime",
            BindingFlags.Static | BindingFlags.NonPublic);

        Assert.NotNull(method);
        Assert.Equal(expected, Assert.IsType<bool>(method!.Invoke(null, [enabled, controller, stage])));
    }

    [Fact]
    public void Repeated_resume_does_not_emit_an_engine_command_or_an_event()
    {
        var host = new FakeMatchRuntimeHost();
        var runtime = CreateGoingLiveAdapter(host);
        runtime.OnNativeRoundStart(false);
        Assert.True(ApplyPayload(runtime, "force_pause", new { }).Ok);
        Assert.Equal("ALREADY_PAUSED", ApplyPayload(runtime, "technical_pause", new { }).Code);
        Assert.True(ApplyPayload(runtime, "force_unpause", new { }).Ok);
        var count = runtime.Events.Count;
        Assert.Equal("ALREADY_RUNNING", ApplyPayload(runtime, "force_unpause", new { }).Code);
        Assert.Equal(count, runtime.Events.Count);
        Assert.Single(host.Log, command => command == "unpause-match");
    }

    [Fact]
    public void Tactical_timer_waits_for_engine_confirmation_and_does_not_resume_a_later_pause()
    {
        var host = new FakeMatchRuntimeHost();
        var runtime = CreateGoingLiveAdapter(host);
        runtime.OnNativeRoundStart(false);
        var timer = new HostedTacticalPause();
        var request = new { roster = "A", requestedAt = 1000L };
        Assert.True(ApplyPayload(runtime, "tactical_pause", request).Ok);
        Assert.False(timer.IsDue(runtime, false, 100));
        Assert.False(timer.IsDue(runtime, true, 110));
        Assert.False(timer.IsDue(runtime, true, 139.99));
        Assert.True(timer.IsDue(runtime, true, 140));
        Assert.True(ApplyPayload(runtime, "force_unpause", new { }).Ok);
        Assert.False(timer.IsDue(runtime, true, 141));

        Assert.True(ApplyPayload(runtime, "tactical_pause", request).Ok);
        Assert.False(timer.IsDue(runtime, true, 142));
        Assert.True(ApplyPayload(runtime, "force_unpause", new { }).Ok);
        Assert.True(ApplyPayload(runtime, "technical_pause", request).Ok);
        Assert.False(timer.IsDue(runtime, true, 200));
        Assert.Equal(MatchPauseState.TechnicalPaused, runtime.Snapshot.PauseState);
        Assert.True(ApplyPayload(runtime, "force_unpause", new { }).Ok);
        Assert.True(ApplyPayload(runtime, "tactical_pause", request).Ok);
        Assert.False(timer.IsDue(runtime, true, 201));
        Assert.True(runtime.Cleanup("map changed").Ok);
        Assert.False(timer.IsDue(runtime, true, 240));
        Assert.Equal(3, host.Log.Count(command => command == "unpause-match"));
    }

    [Fact]
    public void Late_restore_after_abort_cannot_restart_the_match()
    {
        var host = new FakeMatchRuntimeHost { WaitForEngineRestore = true };
        var runtime = CreateGoingLiveAdapter(host);
        Assert.True(runtime.OnNativeRoundStart(false).Ok);
        Assert.True(runtime.Cleanup("disconnect").Ok);
        var before = runtime.Snapshot;
        Assert.False(ApplyPayload(runtime, "restore", new { targetRound = 1 }).Ok);
        Assert.False(ApplyPayload(runtime, "force_unpause", new { }).Ok);
        Assert.Equal(before, runtime.Snapshot);
        Assert.DoesNotContain(host.Log, entry => entry.StartsWith("restore:"));
        Assert.True(runtime.ApplyWebCommand(LoadPayload(), true, "caoren").Ok);
    }

    [Fact]
    public void Same_round_replay_drops_old_stop_vote_even_after_reconnect()
    {
        var host = new FakeMatchRuntimeHost { WaitForEngineRestore = true };
        var runtime = CreateGoingLiveAdapter(host);
        Assert.True(runtime.OnNativeRoundStart(false).Ok);
        var first = new { roster = "A", requestedAt = 1000L };
        Assert.Equal("WAITING_FOR_OTHER_CAPTAIN", ApplyPayload(runtime, "stop", first).Code);
        Assert.True(ApplyPayload(runtime, "restore", new { targetRound = 1 }).Ok);
        Assert.True(ApplyPayload(runtime, "observe_player", new { steamId = "76561198000000001", connected = false }).Ok);
        Assert.Equal("ROUND_RESTORED", runtime.OnNativeRoundStart(false, engineRound: 1).Code);
        Assert.True(ApplyPayload(runtime, "observe_player", new { steamId = "76561198000000001", connected = true, side = "CT" }).Ok);
        Assert.False(runtime.ApplyWebCommand(CommandPayload("force_unpause"), true, "caoren").Ok);
        Assert.True(ApplyPayload(runtime, "force_unpause", new { }).Ok);
        var second = new { roster = "B", requestedAt = 2000L };
        Assert.Equal("WAITING_FOR_OTHER_CAPTAIN", ApplyPayload(runtime, "stop", second).Code);
        Assert.Equal("RESTORE_REQUESTED", ApplyPayload(runtime, "stop", new { roster = "A", requestedAt = 3000L }).Code);
    }

    [Fact]
    public void Pause_and_resume_failures_leave_quota_and_confirmations_retryable()
    {
        var host = new FakeMatchRuntimeHost();
        var runtime = CreateGoingLiveAdapter(host);
        Assert.True(runtime.OnNativeRoundStart(false).Ok);
        var first = new { roster = "A", requestedAt = 1000L };
        var second = new { roster = "B" };
        var before = runtime.Snapshot;
        host.FailNext = "pause-match";
        Assert.False(ApplyPayload(runtime, "tactical_pause", first).Ok);
        Assert.Equal(before, runtime.Snapshot);
        Assert.Empty(runtime.HeartbeatSnapshot.TacticalPauses!);
        Assert.True(ApplyPayload(runtime, "tactical_pause", first).Ok);
        Assert.Equal("WAITING_FOR_OTHER_ROSTER", ApplyPayload(runtime, "confirm_unpause", first).Code);
        var paused = runtime.Snapshot;
        host.FailNext = "unpause-match";
        Assert.False(ApplyPayload(runtime, "confirm_unpause", second).Ok);
        Assert.Equal(paused, runtime.Snapshot);
        Assert.Equal("UNPAUSED", ApplyPayload(runtime, "confirm_unpause", second).Code);
        Assert.Equal(1, Assert.Single(runtime.HeartbeatSnapshot.TacticalPauses!).Used);
        Assert.Single(host.Log, entry => entry == "unpause-match");
    }

    [Fact]
    public void Restart_rejects_damaged_points_and_retries_failed_host_setup()
    {
        var original = CreateGoingLiveAdapter();
        Assert.True(original.OnNativeRoundStart(false).Ok);
        var options = global::CaorenCupPlugin.CaorenCupPlugin.CreatePluginJsonOptions();
        var json = JsonSerializer.Serialize(original.RestorePoints, options);
        var point = Assert.Single(JsonSerializer.Deserialize<RoundRestorePoint[]>(json, options)!);
        var saved = original.HeartbeatSnapshot;
        var host = new FakeMatchRuntimeHost();
        var runtime = new FormalMatchRuntime(host);
        Assert.False(runtime.RecoverFromWeb(LoadPayload(), saved, [point with { RoundNumber = 0 }]).Ok);
        Assert.False(runtime.RecoverFromWeb(LoadPayload(), saved,
            [point with { MatchSnapshot = point.MatchSnapshot with { MatchId = "other" } }]).Ok);
        Assert.Empty(host.Log);
        host.FailNext = "apply-config";
        Assert.False(runtime.RecoverFromWeb(LoadPayload(), saved, [point]).Ok);
        Assert.False(runtime.RequiresAuthority);
        Assert.Contains("restore-config", host.Log);
        Assert.True(runtime.RecoverFromWeb(LoadPayload(), saved, [point]).Ok);
        Assert.Equal(MatchPauseState.TechnicalPaused, runtime.Snapshot.PauseState);
        Assert.True(ApplyPayload(runtime, "restore", new { targetRound = 1 }).Ok);
    }

    [Fact]
    public void Failed_config_after_native_rewind_remains_paused_and_can_retry_only_retained_rounds()
    {
        var host = new FakeMatchRuntimeHost { WaitForEngineRestore = true };
        var runtime = CreateGoingLiveAdapter(host);
        Assert.True(runtime.OnNativeRoundStart(false).Ok);
        Assert.True(runtime.OnNativeRoundEnd(EngineSide.CounterTerrorist).Ok);
        Assert.True(runtime.OnNativeRoundStart(false).Ok);
        Assert.True(ApplyPayload(runtime, "restore", new { targetRound = 1 }).Ok);
        host.FailNext = "apply-config";
        Assert.Equal("RESTORE_FAILED", runtime.OnNativeRoundStart(false, engineRound: 1).Code);
        Assert.Equal(MatchPauseState.TechnicalPaused, runtime.Snapshot.PauseState);
        Assert.Single(runtime.RestorePoints);
        Assert.False(ApplyPayload(runtime, "restore", new { targetRound = 2 }).Ok);
        Assert.True(ApplyPayload(runtime, "restore", new { targetRound = 1 }).Ok);
        Assert.Equal("ROUND_RESTORED", runtime.OnNativeRoundStart(false, engineRound: 1).Code);
        Assert.Equal(3, runtime.Snapshot.RuntimeEpoch);
        Assert.Equal("UNPAUSED", ApplyPayload(runtime, "force_unpause", new { }).Code);
    }

    [Fact]
    public void Failed_rewind_blocks_resume_and_stray_round_events_until_retry_delivers_once()
    {
        var host = new FakeMatchRuntimeHost { WaitForEngineRestore = true };
        var runtime = CreateGoingLiveAdapter(host);
        Assert.True(runtime.OnNativeRoundStart(false).Ok);
        runtime.AttachBridgeStatsCheckpoint(1, new Dictionary<string, BridgePlayerStats>
        {
            ["A"] = new("A", 1, 0, 0, 80),
        });
        var restore = new { targetRound = 1 };
        Assert.True(ApplyPayload(runtime, "restore", restore).Ok);
        host.FailNext = "apply-config";
        Assert.Equal("RESTORE_FAILED", runtime.OnNativeRoundStart(false, engineRound: 1).Code);
        Assert.Null(runtime.TakePendingAbilityRestore());
        Assert.Null(runtime.TakePendingBridgeStatsRestore());
        Assert.False(ApplyPayload(runtime, "force_unpause", new { }).Ok);
        Assert.False(ApplyPayload(runtime, "confirm_unpause", new { roster = "A" }).Ok);
        Assert.DoesNotContain("unpause-match", host.Log);
        Assert.False(runtime.OnNativeRoundStart(false, engineRound: 1).Ok);
        Assert.False(runtime.OnNativeRoundEnd(EngineSide.Terrorist).Ok);
        Assert.True(ApplyPayload(runtime, "restore", restore).Ok);
        Assert.Equal("ROUND_RESTORED", runtime.OnNativeRoundStart(false, engineRound: 1).Code);
        Assert.Equal(runtime.Snapshot.CurrentRoundKey, runtime.TakePendingAbilityRestore()?.RoundKey);
        Assert.Equal(80, runtime.TakePendingBridgeStatsRestore()?["A"].Damage);
        Assert.Null(runtime.TakePendingAbilityRestore());
        Assert.Null(runtime.TakePendingBridgeStatsRestore());
        Assert.False(runtime.OnNativeRoundEnd(EngineSide.Terrorist).Ok);
        host.FailNext = "unpause-match";
        Assert.False(ApplyPayload(runtime, "force_unpause", new { }).Ok);
        Assert.True(ApplyPayload(runtime, "force_unpause", new { }).Ok);
        Assert.True(runtime.OnNativeRoundEnd(EngineSide.Terrorist).Ok);
        Assert.Equal(1, runtime.Snapshot.ScoreB);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Late_restore_confirmation_cannot_open_a_round_before_or_after_timeout_poll(bool pollFirst)
    {
        var original = CreateGoingLiveAdapter();
        Assert.True(original.OnNativeRoundStart(false).Ok);
        Assert.True(original.OnNativeRoundEnd(EngineSide.CounterTerrorist).Ok);
        Assert.True(original.OnNativeRoundStart(false).Ok);
        var time = new AdjustableTimeProvider();
        var host = new FakeMatchRuntimeHost { WaitForEngineRestore = true };
        var runtime = new FormalMatchRuntime(host, time);
        Assert.True(runtime.RecoverFromWeb(LoadPayload(), original.HeartbeatSnapshot, original.RestorePoints).Ok);
        Assert.True(ApplyPayload(runtime, "restore", new { targetRound = 1 }).Ok);
        time.Now = time.Now.AddSeconds(13);
        if (pollFirst) Assert.True(runtime.ExpirePendingRestore());
        Assert.False(runtime.OnNativeRoundStart(false, engineRound: 1).Ok);
        Assert.False(runtime.ExpirePendingRestore());
        Assert.Equal(1, runtime.Snapshot.RuntimeEpoch);
        Assert.Equal(1, runtime.Snapshot.CompletedRounds);
        Assert.Equal(MatchPauseState.TechnicalPaused, runtime.Snapshot.PauseState);
        Assert.Null(runtime.TakePendingAbilityRestore());
        Assert.True(ApplyPayload(runtime, "restore", new { targetRound = 2 }).Ok);
        Assert.False(runtime.OnNativeRoundStart(false, engineRound: 1).Ok);
        Assert.Equal("ROUND_RESTORED", runtime.OnNativeRoundStart(false, engineRound: 2).Code);
        Assert.Equal("round-2", runtime.TakePendingAbilityRestore()?.CheckpointId);
        Assert.True(runtime.Cleanup("stop").Ok);
        Assert.False(ApplyPayload(runtime, "force_unpause", new { }).Ok);
        Assert.False(runtime.OnNativeRoundStart(false, engineRound: 2).Ok);
    }


    [Fact]
    public void Recovered_incomplete_rewind_still_requires_retry_after_reconnect()
    {
        var host = new FakeMatchRuntimeHost { WaitForEngineRestore = true };
        var runtime = CreateGoingLiveAdapter(host);
        Assert.True(runtime.OnNativeRoundStart(false).Ok);
        Assert.True(ApplyPayload(runtime, "restore", new { targetRound = 1 }).Ok);
        host.FailNext = "apply-config";
        Assert.False(runtime.OnNativeRoundStart(false, engineRound: 1).Ok);
        var recovered = new FormalMatchRuntime(host);
        Assert.True(recovered.RecoverFromWeb(LoadPayload(), runtime.HeartbeatSnapshot, runtime.RestorePoints).Ok);
        Assert.True(ApplyPayload(recovered, "observe_player", new { steamId = "76561198000000001", connected = true, side = "CT" }).Ok);
        Assert.False(ApplyPayload(recovered, "force_unpause", new { }).Ok);
        Assert.True(ApplyPayload(recovered, "restore", new { targetRound = 1 }).Ok);
        Assert.Equal("ROUND_RESTORED", recovered.OnNativeRoundStart(false, engineRound: 1).Code);
        Assert.Equal(3, recovered.TakePendingAbilityRestore()?.RuntimeEpoch);
        Assert.True(ApplyPayload(recovered, "force_unpause", new { }).Ok);
    }


    private static FormalMatchRuntime CreateLoadedAdapter(FakeMatchRuntimeHost? host = null) =>
        CreateLoadedAdapter(out _, host);

    private static FormalMatchRuntime CreateLoadedAdapter(out AdjustableTimeProvider time, FakeMatchRuntimeHost? host = null)
    {
        time = new AdjustableTimeProvider();
        var adapter = new FormalMatchRuntime(host ?? new FakeMatchRuntimeHost(), time);
        Assert.True(adapter.ApplyWebCommand(LoadPayload(), true, "caoren").Ok);
        return adapter;
    }

    private static FormalMatchRuntime CreateGoingLiveAdapter(FakeMatchRuntimeHost? host = null)
    {
        var adapter = CreateLoadedAdapter(out var time, host);
        ApplyPayload(adapter, "observe_player", new { steamId = "76561198000000001", side = "CT", connected = true });
        ApplyPayload(adapter, "observe_player", new { steamId = "76561198100000001", side = "T", connected = true });
        ApplyPayload(adapter, "set_ready", new { steamId = "76561198000000001", ready = true });
        ApplyPayload(adapter, "set_ready", new { steamId = "76561198100000001", ready = true });
        Apply(adapter, "begin_warmup");
        time.Now = time.Now.AddSeconds(20);
        Apply(adapter, "begin_ready_check");
        ApplyPayload(adapter, "begin_going_live", new { force = false, abilitySyncConfirmed = true });
        return adapter;
    }

    private static MatchCommandResult Apply(FormalMatchRuntime adapter, string action)
    {
        var result = adapter.ApplyWebCommand(CommandPayload(action), true, "caoren");
        Assert.True(result.Ok, result.Message);
        return result;
    }

    private static MatchCommandResult ApplyPayload(FormalMatchRuntime adapter, string action, object extra)
    {
        var basePayload = new Dictionary<string, object?>
        {
            ["action"] = action,
            ["matchId"] = "match-bridge",
            ["revision"] = 3,
            ["runtimeEpoch"] = adapter.Snapshot.RuntimeEpoch,
        };
        foreach (var property in JsonSerializer.SerializeToElement(extra).EnumerateObject())
            basePayload[property.Name] = JsonSerializer.Deserialize<object>(property.Value.GetRawText());
        return adapter.ApplyWebCommand(JsonSerializer.SerializeToElement(basePayload), true, "caoren");
    }

    private static JsonElement LoadPayload() => JsonSerializer.SerializeToElement(new
    {
        action = "load",
        matchId = "match-bridge",
        revision = 3,
        mapName = "de_mirage",
        teamAName = "A队",
        teamBName = "B队",
        teamAInitialSide = "CT",
        seats = new[]
        {
            new { seatId = "seat-a1", roster = "A", steamId = "76561198000000001", name = "A1", isCaptain = true },
            new { seatId = "seat-b1", roster = "B", steamId = "76561198100000001", name = "B1", isCaptain = true },
        },
    });

    private static JsonElement CommandPayload(string action, long runtimeEpoch = 1) => JsonSerializer.SerializeToElement(new
    {
        action,
        matchId = "match-bridge",
        revision = 3,
        runtimeEpoch,
    });

    private static MatchRuntimeSnapshot Snapshot() => new(
        "match-heartbeat",
        2,
        4,
        MatchStage.SecondHalf,
        MatchPauseState.Running,
        9,
        8,
        17,
        0,
        0,
        EngineSide.Terrorist,
        false,
        null,
        30);

    private sealed class FakeMatchRuntimeHost : IMatchRuntimeHost
    {
        public List<string> Log { get; } = [];
        public List<string> MutableDemoSegments { get; } = [];
        public IReadOnlyList<string> DemoSegments => MutableDemoSegments;
        public bool WaitForEngineRestore { get; init; }
        public string? WarmupError { get; init; }
        public List<string> WarmupFailures { get; } = [];

        public string? FailNext { get; set; }

        private void Run(string command)
        {
            if (FailNext == command)
            {
                FailNext = null;
                throw new IOException(command);
            }
            Log.Add(command);
        }

        public void ApplyFormalMatchConfig() => Run("apply-config");
        public string? FindWarmupConfigurationError() => WarmupError;
        public void NotifyWarmupFailure(string reason) => WarmupFailures.Add(reason);

        public void ExecuteGoingLive() => Log.Add("going-live");

        public void SwapSides() => Log.Add("swap-sides");

        public void StartDemo(MatchDefinition definition)
        {
            Log.Add("start-demo");
            MutableDemoSegments.Add("fake.dem");
        }

        public void StopDemo() => Log.Add("stop-demo");

        public void PauseMatch() => Run("pause-match");

        public void UnpauseMatch() => Run("unpause-match");

        public bool RestoreFormalMatchConfig()
        {
            Log.Add("restore-config");
            return true;
        }

        public string ReadCvar(string name, string fallback) => fallback;

        public void Execute(string command) { }

        public void Pause() => Log.Add("pause-match");

        public void RestoreValveBackup(string fileName) => Log.Add("restore:" + fileName);

        public void StartDemo(string fileName) { }
    }
}
