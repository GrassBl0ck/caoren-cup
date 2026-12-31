using Caoren;
using Caoren.AbilityMode;
using CaotaiCup.Gamemodes.Ability;
using Xunit;

namespace CaotaiCup.GamePlugin.Tests;

public sealed class AbilityRuntimeControllerTests
{
    private const string Digest = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    [Theory]
    [InlineData(0, "充能 +2")]
    [InlineData(11, "充能 +1")]
    [InlineData(12, "充能已满")]
    public async Task Death_prompts_match_the_charge_actually_added(int charge, string message)
    {
        var catalog = Catalog();
        await using var persistence = new RuntimePersistence(RuntimePath(), catalog);
        var controller = new AbilityRuntimeController(catalog, persistence);
        await controller.InitializeFromConfirmedAsync(Config());
        Assert.True((await controller.HandleAsync(Envelope("start"))).Ok);
        var seats = controller.Runtime.State!.Seats;
        foreach (var seat in seats.Values) controller.Runtime.Charges.Add(seat, charge, ChargeReason.Test);
        var key = seats["A1"].BeginLife("round-1");
        Assert.True((await controller.OnDeathAsync(key, "A1", "B1")).Counted);
        Assert.False((await controller.OnDeathAsync(key, "A1", "B1")).Counted);
        var now = DateTimeOffset.UtcNow;
        Assert.Equal($"死亡，{message}", controller.Hud.BuildSnapshot(seats["A1"], now, true).Prompt);
        Assert.Equal($"击杀敌人，{message}", controller.Hud.BuildSnapshot(seats["B1"], now, true).Prompt);
    }

    [Fact]
    public async Task Only_an_accepted_round_change_ends_active_skills()
    {
        var catalog = AbilityDefinitionCatalog.CreateProduction();
        await using var persistence = new RuntimePersistence(RuntimePath(), catalog);
        var controller = new AbilityRuntimeController(catalog, persistence);
        var roles = new AbilityRoleCoordinator(AbilityRoleRegistry.Create(null), controller.Movement);
        controller.Runtime.BeforeRoundChange += roles.OnRoundEnded;
        await controller.InitializeFromConfirmedAsync(Config());
        Assert.True((await controller.HandleAsync(Envelope("start"))).Ok);
        var state = controller.Runtime.State!;
        roles.BindSeats(state.Seats.Values);
        var tank = state.Seats["B1"];
        var now = DateTimeOffset.UtcNow;
        roles.Tank.ActivateUltimate(tank, roles.Movement, now);
        var next = Envelope("round_start") with { RoundKey = "round-2" };
        Assert.False((await controller.HandleAsync(next with { RuntimeEpoch = 3 })).Ok);
        Assert.Equal("DUPLICATE_ROUND", (await controller.HandleAsync(Envelope("start"))).Code);
        Assert.Equal("DUPLICATE_ROUND", (await controller.HandleAsync(Envelope("round_start"))).Code);
        Assert.True(roles.Tank.IsUltimateActive(tank, now));
        Assert.True((await controller.HandleAsync(next)).Ok);
        Assert.False(roles.Tank.IsUltimateActive(tank, now));
    }

    [Theory]
    [InlineData("round_start", "round-1")]
    [InlineData("start", "round-1")]
    [InlineData("round_control", "round-1")]
    [InlineData("round_control", "round-3")]
    public async Task Late_commands_cannot_rewind_or_pre_settle_another_round(string action, string key)
    {
        await using var persistence = new RuntimePersistence(RuntimePath(), Catalog());
        var controller = new AbilityRuntimeController(Catalog(), persistence);
        await controller.InitializeFromConfirmedAsync(Config());
        Assert.True((await controller.HandleAsync(Envelope("start"))).Ok);
        Assert.True((await controller.HandleAsync(Envelope("round_start") with { RoundKey = "round-2" })).Ok);
        var seat = controller.Runtime.State!.Seats["A1"];
        seat.MarkChargePurchased();
        Assert.True(controller.Runtime.QueueSubstitution("A1", "76561198000000999").Ok);

        var late = await controller.HandleAsync(Envelope(action) with { RoundKey = key, Outcome = "draw" });
        Assert.False(late.Ok);
        Assert.Equal("round-2", controller.Runtime.State.CurrentRoundKey);
        Assert.True(seat.ChargePurchasedThisRound);
        Assert.Equal("76561198000000001", seat.CurrentSteamId);
        Assert.True((await controller.OnRoundStartAsync("round-3")).Ok);
        Assert.Equal("76561198000000999", seat.CurrentSteamId);
        Assert.True((await controller.OnRoundCompletedAsync("round-3", RoundOutcome.TeamAWin)).Counted);
        Assert.True((await controller.HandleAsync(Envelope("stop"))).Ok);
        Assert.Null(controller.Runtime.State);
        Assert.True((await controller.InitializeFromConfirmedAsync(Config())).Ok);
        Assert.True((await controller.HandleAsync(Envelope("start"))).Ok);
        Assert.Equal(1000, controller.Runtime.State!.Seats["A1"].NextChargePrice);
    }

    [Fact]
    public async Task Hot_reload_restores_state_before_duplicate_confirmed_config_is_applied()
    {
        var path = RuntimePath();
        var catalog = Catalog();
        var original = new AbilityMatchRuntime(catalog);
        original.ApplyConfirmed(Config());
        original.Start(Identity());
        original.BeginRound("round-1");
        original.Charges.Add(original.State!.Seats["A1"], 6, ChargeReason.Test);
        original.State.Seats["A1"].MarkAbilityUsed();
        await using (var writer = new RuntimePersistence(path, catalog))
            await writer.SaveNowAsync(original.State);

        await using var persistence = new RuntimePersistence(path, catalog);
        var controller = new AbilityRuntimeController(catalog, persistence);
        var restored = await controller.InitializeFromConfirmedAsync(Config());
        var duplicate = await controller.InitializeFromConfirmedAsync(Config() with { SyncId = "retry" });

        Assert.True(restored.Restored);
        Assert.True(duplicate.Duplicate);
        Assert.Equal(AbilityRuntimeLifecycle.Armed, controller.Runtime.State!.Lifecycle);
        Assert.False(controller.Hud.IsRunning);
        Assert.Equal(6, controller.Runtime.State!.Seats["A1"].Charge);
        Assert.True(controller.Runtime.State.Seats["A1"].AbilityUsedThisRound);
    }

    [Fact]
    public async Task Start_requires_matching_identity_and_starts_hud_at_supplied_round()
    {
        await using var persistence = new RuntimePersistence(RuntimePath(), Catalog());
        var controller = new AbilityRuntimeController(Catalog(), persistence);
        await controller.InitializeFromConfirmedAsync(Config());

        Assert.False((await controller.HandleAsync(Envelope("start") with { Revision = 99 })).Ok);
        Assert.True((await controller.HandleAsync(Envelope("start") with { RoundKey = "round-3" })).Ok);
        Assert.Equal(AbilityRuntimeLifecycle.Running, controller.Runtime.State!.Lifecycle);
        Assert.Equal("round-3", controller.Runtime.State.CurrentRoundKey);
        Assert.True(controller.Hud.IsRunning);
        Assert.Equal(4, controller.Runtime.State.RuntimeEpoch);
    }

    [Fact]
    public async Task Commands_from_an_old_runtime_epoch_are_rejected()
    {
        await using var persistence = new RuntimePersistence(RuntimePath(), Catalog());
        var controller = new AbilityRuntimeController(Catalog(), persistence);
        await controller.InitializeFromConfirmedAsync(Config());
        await controller.HandleAsync(Envelope("start"));

        var stale = await controller.HandleAsync(Envelope("substitute") with
        {
            RuntimeEpoch = 3,
            SeatId = "A1",
            SteamId = "76561198000000999",
        });

        Assert.False(stale.Ok);
        Assert.Equal("IDENTITY_MISMATCH", stale.Code);
        Assert.Equal("76561198000000001", controller.Runtime.State!.Seats["A1"].CurrentSteamId);
    }

    [Fact]
    public async Task Every_later_round_uses_the_authoritative_round_start_key()
    {
        await using var persistence = new RuntimePersistence(RuntimePath(), Catalog());
        var controller = new AbilityRuntimeController(Catalog(), persistence);
        await controller.InitializeFromConfirmedAsync(Config());
        await controller.HandleAsync(Envelope("start"));

        var next = await controller.HandleAsync(Envelope("round_start") with { RoundKey = "match-1:4:round-2" });
        var duplicate = await controller.HandleAsync(Envelope("round_start") with { RoundKey = "match-1:4:round-2" });

        Assert.True(next.Ok);
        Assert.True(duplicate.Ok);
        Assert.Equal("DUPLICATE_ROUND", duplicate.Code);
        Assert.Equal("match-1:4:round-2", controller.Runtime.State!.CurrentRoundKey);
    }

    [Fact]
    public async Task Restore_loads_a_safe_checkpoint_and_moves_to_the_new_epoch()
    {
        await using var persistence = new RuntimePersistence(RuntimePath(), Catalog());
        var controller = new AbilityRuntimeController(Catalog(), persistence);
        await controller.InitializeFromConfirmedAsync(Config());
        await controller.HandleAsync(Envelope("start"));
        controller.Runtime.Charges.Add(controller.Runtime.State!.Seats["A1"], 3, ChargeReason.Test);
        await controller.HandleAsync(Envelope("round_start") with { RoundKey = "match-1:4:round-2" });
        controller.Runtime.Charges.Add(controller.Runtime.State.Seats["A1"], 6, ChargeReason.Test);

        var restored = await controller.HandleAsync(Envelope("restore") with
        {
            RuntimeEpoch = 5,
            RoundKey = "match-1:5:round-2",
            CheckpointId = "round-2",
        });
        var stale = await controller.HandleAsync(Envelope("stop") with { RuntimeEpoch = 4 });

        Assert.True(restored.Ok);
        Assert.Equal(5, controller.Runtime.State!.RuntimeEpoch);
        Assert.Equal("match-1:5:round-2", controller.Runtime.State.CurrentRoundKey);
        Assert.Equal(3, controller.Runtime.State.Seats["A1"].Charge);
        Assert.False(stale.Ok);
        Assert.True(controller.Hud.IsRunning);
    }

    [Fact]
    public async Task Stop_clears_runtime_hud_movement_and_persisted_file()
    {
        var path = RuntimePath();
        await using var persistence = new RuntimePersistence(path, Catalog());
        var controller = new AbilityRuntimeController(Catalog(), persistence);
        await controller.InitializeFromConfirmedAsync(Config());
        await controller.HandleAsync(Envelope("start"));
        controller.Movement.Set("A1", "base", 0.9);

        Assert.True((await controller.HandleAsync(Envelope("stop"))).Ok);

        Assert.Null(controller.Runtime.State);
        Assert.False(controller.Hud.IsRunning);
        Assert.Equal(1, controller.Movement.GetCombined("A1"));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task Formal_abort_discards_the_matching_armed_config_before_any_round()
    {
        var path = RuntimePath();
        await using var persistence = new RuntimePersistence(path, Catalog());
        var controller = new AbilityRuntimeController(Catalog(), persistence);
        await persistence.SaveConfirmedConfigAsync(Config());
        await controller.InitializeFromConfirmedAsync(Config());

        Assert.False((await controller.HandleAsync(Envelope("stop") with { Revision = 99 })).Ok);
        Assert.False((await controller.HandleAsync(Envelope("round_start"))).Ok);
        Assert.NotNull(controller.Runtime.State);
        Assert.True(File.Exists(path));

        Assert.True((await controller.HandleAsync(Envelope("stop"))).Ok);
        Assert.Null(controller.Runtime.State);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task Confirming_a_revision_cancels_the_previous_pending_runtime_snapshot()
    {
        var path = RuntimePath();
        var catalog = Catalog();
        await using var persistence = new RuntimePersistence(path, catalog, TimeSpan.FromSeconds(2));
        var runtime = new AbilityMatchRuntime(catalog);
        runtime.ApplyConfirmed(Config());
        persistence.Schedule(runtime.State!);

        var next = Config() with { SyncId = "sync-next", Revision = 2, ContentDigest = new string('b', 64) };
        await persistence.SaveConfirmedConfigAsync(next);
        await persistence.WaitForPendingWriteAsync();

        var saved = await persistence.LoadConfirmedConfigAsync();
        Assert.Equal(2, saved?.Revision);
        using var json = System.Text.Json.JsonDocument.Parse(await File.ReadAllTextAsync(path));
        Assert.Equal(System.Text.Json.JsonValueKind.Null, json.RootElement.GetProperty("runtime").ValueKind);
    }

    [Fact]
    public async Task Substitute_and_non_scoring_round_control_are_identity_checked_and_persisted()
    {
        await using var persistence = new RuntimePersistence(RuntimePath(), Catalog());
        var controller = new AbilityRuntimeController(Catalog(), persistence);
        await controller.InitializeFromConfirmedAsync(Config());
        await controller.HandleAsync(Envelope("start"));

        var substitute = await controller.HandleAsync(Envelope("substitute") with
        {
            SeatId = "A1",
            SteamId = "76561198000000999",
        });
        var control = await controller.HandleAsync(Envelope("round_control") with
        {
            RoundKey = "round-1",
            Outcome = "admin_cancelled",
        });
        await controller.OnRoundStartAsync("round-2");

        Assert.True(substitute.Ok);
        Assert.True(control.Ok);
        Assert.Equal("76561198000000999", controller.Runtime.State!.Seats["A1"].CurrentSteamId);
        Assert.All(controller.Runtime.State.Seats.Values, seat => Assert.Equal(0, seat.Charge));
    }

    [Fact]
    public async Task Confirmed_disabled_config_is_accepted_without_activating_runtime()
    {
        await using var persistence = new RuntimePersistence(RuntimePath(), Catalog());
        var controller = new AbilityRuntimeController(Catalog(), persistence);

        var result = await controller.InitializeFromConfirmedAsync(Config() with { AbilityModeEnabled = false });

        Assert.True(result.Ok);
        Assert.Null(controller.Runtime.State);
        Assert.False(controller.Hud.IsRunning);
    }

    [Fact]
    public async Task Rejected_bp_revision_keeps_running_round_and_restart_baseline()
    {
        var path = RuntimePath();
        var catalog = Catalog();
        await using var store = new RuntimePersistence(path, catalog);
        var controller = new AbilityRuntimeController(catalog, store);
        Assert.True((await controller.CommitConfirmedConfigAsync(Config())).Ok);
        Assert.True((await controller.HandleAsync(Envelope("start"))).Ok);
        var running = controller.Runtime.State!;
        running.Seats["A1"].MarkAbilityUsed();
        await controller.FlushNowAsync();

        var next = Config() with { Revision = 2, ContentDigest = new string('b', 64) };
        next.Seats[0] = next.Seats[0] with { AbilityId = "witch" }; // Not in this runtime catalog.
        Assert.False((await controller.CommitConfirmedConfigAsync(next)).Ok);
        Assert.Same(running, controller.Runtime.State);
        await controller.FlushNowAsync();

        await using var restarted = new RuntimePersistence(path, catalog);
        Assert.Equal(1, (await restarted.LoadConfirmedConfigAsync())?.Revision);
        var restored = await restarted.LoadAsync(Identity());
        Assert.Equal("round-1", restored?.CurrentRoundKey);
        Assert.True(restored!.Seats["A1"].AbilityUsedThisRound);
    }

    [Fact]
    public async Task Committed_bp_revision_cannot_be_overwritten_by_a_late_round_save()
    {
        var catalog = Catalog();
        await using var store = new RuntimePersistence(RuntimePath(), catalog);
        var controller = new AbilityRuntimeController(catalog, store);
        Assert.True((await controller.CommitConfirmedConfigAsync(Config())).Ok);
        var old = controller.Runtime.State!;
        var next = Config() with { SyncId = "new", Revision = 2, ContentDigest = new string('b', 64) };
        Assert.True((await controller.CommitConfirmedConfigAsync(next)).Ok);
        await store.SaveNowAsync(old);

        Assert.Equal(2, (await store.LoadConfirmedConfigAsync())?.Revision);
        Assert.NotNull(await store.LoadAsync(new(next.MatchId, 2, next.ContentDigest, 0)));
        Assert.Null(await store.LoadAsync(Identity() with { RuntimeEpoch = 0 }));
    }

    [Fact]
    public async Task Stop_preserves_running_match_on_delete_failure_and_allows_retry()
    {
        if (!OperatingSystem.IsWindows()) return; // FileShare.Read prevents deletion on Windows.
        var path = RuntimePath();
        await using var store = new RuntimePersistence(path, Catalog());
        var controller = new AbilityRuntimeController(Catalog(), store);
        Assert.True((await controller.CommitConfirmedConfigAsync(Config())).Ok);
        Assert.True((await controller.HandleAsync(Envelope("start"))).Ok);
        var running = controller.Runtime.State;
        using (File.OpenRead(path))
        {
            await Assert.ThrowsAnyAsync<IOException>(() => controller.HandleAsync(Envelope("stop")));
            Assert.Same(running, controller.Runtime.State);
            Assert.True(controller.Hud.IsRunning);
            Assert.NotNull(await store.LoadAsync(Identity()));
            Assert.NotNull(await store.LoadCheckpointAsync("round-1", Identity()));
        }
        Assert.True((await controller.HandleAsync(Envelope("stop"))).Ok);
        Assert.Null(controller.Runtime.State);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task Stopped_match_cannot_publish_a_late_snapshot()
    {
        var path = RuntimePath();
        await using var store = new RuntimePersistence(path, Catalog(), TimeSpan.FromMilliseconds(10));
        var controller = new AbilityRuntimeController(Catalog(), store);
        Assert.True((await controller.CommitConfirmedConfigAsync(Config())).Ok);
        var old = controller.Runtime.State!;
        Assert.True((await controller.HandleAsync(Envelope("stop"))).Ok);
        store.Schedule(old);
        await store.WaitForPendingWriteAsync();
        Assert.False(File.Exists(path));
        await store.SaveNowAsync(old);
        Assert.False(File.Exists(path));
        Assert.True((await controller.InitializeFromConfirmedAsync(Config())).Ok);
        await store.WaitForPendingWriteAsync();
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task Interrupted_start_retries_the_checkpoint_before_reporting_success()
    {
        var path = RuntimePath();
        await using var store = new RuntimePersistence(path, Catalog());
        var controller = new AbilityRuntimeController(Catalog(), store);
        Assert.True((await controller.CommitConfirmedConfigAsync(Config())).Ok);
        var blocked = path + ".checkpoints";
        await File.WriteAllTextAsync(blocked, "blocked");
        await Assert.ThrowsAnyAsync<IOException>(() => controller.HandleAsync(Envelope("start")));
        File.Delete(blocked);

        var retry = await controller.HandleAsync(Envelope("start"));
        Assert.True(retry.Ok);
        Assert.Null(retry.Code);
        Assert.True(controller.Hud.IsRunning);
        Assert.NotNull(await store.LoadCheckpointAsync("round-1", Identity()));
        Assert.NotNull(await store.LoadAsync(Identity()));
        Assert.Equal("DUPLICATE_ROUND", (await controller.HandleAsync(Envelope("start"))).Code);
    }


    [Theory]
    [InlineData("restore")]
    [InlineData("substitute")]
    [InlineData("round_control")]
    [InlineData("round_end")]
    public async Task A_failed_round_save_does_not_consume_the_retry(string action)
    {
        var path = RuntimePath();
        await using var store = new RuntimePersistence(path, Catalog());
        var controller = new AbilityRuntimeController(Catalog(), store);
        Assert.True((await controller.CommitConfirmedConfigAsync(Config())).Ok);
        Assert.True((await controller.HandleAsync(Envelope("start"))).Ok);
        var original = controller.Runtime.State!;
        controller.Runtime.Charges.Add(original.Seats["A1"], 3, ChargeReason.Test);
        await controller.FlushNowAsync();
        var command = action switch
        {
            "restore" => Envelope(action) with { RuntimeEpoch = 5, RoundKey = "match-1:5:round-1", CheckpointId = "round-1" },
            "substitute" => Envelope(action) with { SeatId = "A1", SteamId = "76561198000000999" },
            _ => Envelope(action) with { Outcome = "admin_cancelled" },
        };

        async Task<bool> Apply() => action == "round_end"
            ? (await controller.OnRoundCompletedAsync("round-1", RoundOutcome.TeamAWin)).Counted
            : (await controller.HandleAsync(command)) is { Ok: true, Code: not "DUPLICATE_ROUND" };

        // A directory cannot be replaced by a save file, on Windows or Linux.
        var saved = path + ".test-original";
        File.Move(path, saved);
        try
        {
            Directory.CreateDirectory(path);
            var error = await Record.ExceptionAsync(async () => { await Apply(); });
            Assert.True(error is IOException or UnauthorizedAccessException);
        }
        finally
        {
            Directory.Delete(path);
            File.Move(saved, path);
        }

        Assert.Same(original, controller.Runtime.State);
        Assert.Equal(4, original.RuntimeEpoch);
        Assert.Equal(3, original.Seats["A1"].Charge);
        Assert.Null(original.Seats["A1"].PendingSubstituteSteamId);
        Assert.DoesNotContain("round-1", original.SettledRounds);
        Assert.True(await Apply());
        Assert.False(await Apply());
        var expected = action == "restore" ? Identity() with { RuntimeEpoch = 5 } : Identity();
        var restored = await store.LoadAsync(expected);
        Assert.NotNull(restored);
        Assert.Equal(action switch { "round_end" => 4, "restore" => 0, _ => 3 }, restored.Seats["A1"].Charge);
        Assert.Equal(action == "substitute" ? command.SteamId : null, restored.Seats["A1"].PendingSubstituteSteamId);
        Assert.Equal(action is "round_end" or "round_control", restored.SettledRounds.Contains("round-1"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Interrupted_stop_restores_checkpoints_only_when_the_main_file_survived(bool keepMain)
    {
        var path = RuntimePath();
        await using (var writer = new RuntimePersistence(path, Catalog()))
        {
            var controller = new AbilityRuntimeController(Catalog(), writer);
            Assert.True((await controller.CommitConfirmedConfigAsync(Config())).Ok);
            Assert.True((await controller.HandleAsync(Envelope("start"))).Ok);
            Assert.True((await controller.HandleAsync(Envelope("round_start") with { RoundKey = "round-2" })).Ok);
        }

        var checkpoints = path + ".checkpoints";
        Directory.Move(checkpoints, checkpoints + ".stopping");
        if (!keepMain) File.Delete(path);
        await using var reader = new RuntimePersistence(path, Catalog());
        Assert.Equal(keepMain, await reader.LoadAsync(Identity()) is not null);
        Assert.Equal(keepMain, await reader.LoadCheckpointAsync("round-1", Identity()) is not null);
        Assert.Equal(keepMain, await reader.LoadCheckpointAsync("round-2", Identity()) is not null);
        await reader.DeleteAsync();
        Assert.Null(await reader.LoadCheckpointAsync("round-2", Identity()));
    }

    [Fact]
    public async Task Locked_checkpoint_keeps_the_full_set_for_a_stop_retry()
    {
        if (!OperatingSystem.IsWindows()) return;
        var path = RuntimePath();
        await using var store = new RuntimePersistence(path, Catalog());
        var controller = new AbilityRuntimeController(Catalog(), store);
        Assert.True((await controller.CommitConfirmedConfigAsync(Config())).Ok);
        Assert.True((await controller.HandleAsync(Envelope("start"))).Ok);
        Assert.True((await controller.HandleAsync(Envelope("round_start") with { RoundKey = "round-2" })).Ok);
        using (File.OpenRead(Path.Combine(path + ".checkpoints", "round-2.json")))
        {
            await Assert.ThrowsAnyAsync<IOException>(() => controller.HandleAsync(Envelope("stop")));
            Assert.NotNull(await store.LoadCheckpointAsync("round-1", Identity()));
            Assert.NotNull(await store.LoadAsync(Identity()));
        }
        Assert.True((await controller.HandleAsync(Envelope("stop"))).Ok);
        Assert.False(File.Exists(path));
        Assert.False(Directory.Exists(path + ".checkpoints"));
        Assert.False(Directory.Exists(path + ".checkpoints.stopping"));
    }

    private static string RuntimePath()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "runtime-controller-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, "ability-runtime-state.json");
    }

    private static AbilityRuntimeEnvelope Envelope(string action) => new(
        Action: action,
        MatchId: "match-1",
        Revision: 1,
        ContentDigest: Digest,
        RuntimeEpoch: 4,
        RoundKey: "round-1");

    private static AbilityRuntimeIdentity Identity() => new("match-1", 1, Digest, 4);

    private static AbilityDefinitionCatalog Catalog() => AbilityDefinitionCatalog.CreateForRuntime([
        new("medic", "医师", 12, AbilityReleaseModel.A),
        new("tank", "坦克", 12, AbilityReleaseModel.B, FixedCost: 8),
    ]);

    private static AbilitySyncConfig Config() => new()
    {
        ProtocolVersion = 1,
        SyncId = "sync-1",
        MatchId = "match-1",
        Revision = 1,
        CatalogVersion = "ability-catalog-v1",
        AbilityModeEnabled = true,
        ContentDigest = Digest,
        Seats =
        [
            new() { PlayerId = "A1", SteamId = "76561198000000001", RosterTeam = "A", InitialSide = "CT", AbilityId = "medic" },
            new() { PlayerId = "B1", SteamId = "76561198000000002", RosterTeam = "B", InitialSide = "T", AbilityId = "tank" },
        ],
    };

    [Fact]
    public async Task Production_controller_rejects_a_selected_disabled_role_before_arming()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ability-disabled-{Guid.NewGuid():N}.json");
        var catalog = AbilityDefinitionCatalog.CreateProduction();
        await using var persistence = new RuntimePersistence(path, catalog);
        var registry = AbilityRoleRegistry.Create(new AbilityRoleSettings { MedicEnabled = false });
        var controller = new AbilityRuntimeController(catalog, persistence, registry);

        var result = await controller.InitializeFromConfirmedAsync(Config());

        Assert.False(result.Ok);
        Assert.Equal("ROLE_DISABLED", result.Code);
        Assert.Null(controller.Runtime.State);
    }
}
