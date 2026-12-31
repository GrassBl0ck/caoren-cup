namespace Caoren.AbilityMode;

public sealed record RuntimeInitializationResult(
    bool Ok,
    bool Restored = false,
    bool Duplicate = false,
    bool ReplacedPreviousMatch = false,
    string? Code = null);

public sealed class AbilityRuntimeController
{
    private readonly SemaphoreSlim _transitionGate = new(1, 1);
    private (AbilityMatchState State, string Round, bool NeedsCheckpoint, bool Activate)? _interruptedStart;
    private readonly AbilityDefinitionCatalog _catalog;
    private readonly RuntimePersistence _persistence;
    private readonly AbilityRoleRegistry? _roles;

    public AbilityRuntimeController(
        AbilityDefinitionCatalog catalog,
        RuntimePersistence persistence,
        AbilityRoleRegistry? roles = null)
    {
        _catalog = catalog;
        Runtime = new AbilityMatchRuntime(catalog);
        _persistence = persistence;
        _roles = roles;
    }

    public AbilityMatchRuntime Runtime { get; }
    public AbilityHudService Hud { get; } = new();
    public MovementModifierService Movement { get; } = new();

    // Keep identity checks, disk publication and in-memory installation in one
    // transition. The store's write gate alone cannot protect the other two.
    private async Task<T> TransitionAsync<T>(Func<Task<T>> action)
    {
        await _transitionGate.WaitAsync();
        try { return await action(); }
        finally { _transitionGate.Release(); }
    }

    internal Task<RuntimeInitializationResult> CommitConfirmedConfigAsync(
        AbilitySyncConfig config, AbilityRoleCoordinator? roles = null) =>
        TransitionAsync(() => CommitCoreAsync(config, roles));

    private async Task<RuntimeInitializationResult> CommitCoreAsync(
        AbilitySyncConfig config, AbilityRoleCoordinator? roles)
    {
        AbilityMatchState? next = null;
        Action? installSeats = null;
        if (config.AbilityModeEnabled)
        {
            if (_roles?.ValidateSelectedRoles(config) is { Ok: false } validation)
                return new(false, Code: validation.Code);
            var candidate = new AbilityMatchRuntime(_catalog);
            var activation = candidate.ApplyConfirmed(config);
            if (!activation.Activated) return new(false, Code: activation.Code);
            next = candidate.State!;
            installSeats = roles?.PrepareFreshSeats(next.Seats.Values);
        }

        await _persistence.CommitAsync(config, next);
        if (next is null)
        {
            Hud.Stop();
            Movement.ClearAll();
            Runtime.Stop();
            return new(true, Code: "MODE_DISABLED");
        }
        Runtime.Restore(next);
        installSeats?.Invoke();
        return new(true);
    }

    public Task<RuntimeInitializationResult> InitializeFromConfirmedAsync(AbilitySyncConfig config) =>
        TransitionAsync(() => InitializeFromConfirmedCoreAsync(config));

    private async Task<RuntimeInitializationResult> InitializeFromConfirmedCoreAsync(AbilitySyncConfig config)
    {
        if (!config.AbilityModeEnabled)
        {
            _persistence.SetConfirmedConfig(config);
            Hud.Stop();
            Movement.ClearAll();
            Runtime.Stop();
            return new(true, Code: "MODE_DISABLED");
        }
        if (_roles is not null)
        {
            var roleValidation = _roles.ValidateSelectedRoles(config);
            if (!roleValidation.Ok)
                return new(false, Code: roleValidation.Code);
        }
        var identity = new AbilityRuntimeIdentity(config.MatchId, config.Revision, config.ContentDigest, 0);
        if (Runtime.State is null)
        {
            var restored = await _persistence.LoadAsync(identity);
            if (restored is not null)
            {
                restored.Lifecycle = AbilityRuntimeLifecycle.Armed;
                _persistence.SetConfirmedConfig(config);
                Runtime.Restore(restored);
                return new(true, Restored: true);
            }
        }

        var result = Runtime.ApplyConfirmed(config);
        if (!result.Activated) return new(false, Code: result.Code);
        _persistence.SetConfirmedConfig(config);
        if (!result.Duplicate && Runtime.State is not null) _persistence.Schedule(Runtime.State);
        return new(true, Duplicate: result.Duplicate, ReplacedPreviousMatch: result.ReplacedPreviousMatch);
    }

    public Task<RuntimeOperationResult> HandleAsync(AbilityRuntimeEnvelope envelope) =>
        TransitionAsync(() => HandleCoreAsync(envelope));

    private async Task<RuntimeOperationResult> HandleCoreAsync(AbilityRuntimeEnvelope envelope)
    {
        if (envelope.Action == "start")
        {
            if (string.IsNullOrWhiteSpace(envelope.RoundKey)) return new(false, "ROUND_KEY_REQUIRED");
            if (Runtime.State is { } state && state.CurrentRoundKey != envelope.RoundKey
                && state.SettledRounds.Contains(envelope.RoundKey)) return new(false, "STALE_ROUND");
            var running = Runtime.State?.Lifecycle == AbilityRuntimeLifecycle.Running;
            var start = Runtime.Start(envelope.Identity);
            if (!start.Ok) return start;
            return await BeginRoundAsync(envelope.RoundKey, activate: true, running: running);
        }

        if (envelope.Action == "restore") return await RestoreCheckpointAsync(envelope);

        var identity = ValidateCurrentIdentity(envelope.Identity, allowUnstartedStop: envelope.Action == "stop");
        if (!identity.Ok) return identity;
        switch (envelope.Action)
        {
            case "round_start":
                return await BeginRoundAsync(envelope.RoundKey ?? string.Empty);
            case "stop":
                return await ClearCoreAsync();
            case "substitute":
                return await QueueSubstitutionAsync(envelope.SeatId ?? string.Empty, envelope.SteamId ?? string.Empty);
            case "round_control":
                var outcome = envelope.Outcome switch
                {
                    "draw" => RoundOutcome.Draw,
                    "restarted" => RoundOutcome.Restarted,
                    "admin_cancelled" => RoundOutcome.AdminCancelled,
                    _ => (RoundOutcome?)null,
                };
                if (outcome is null) return new(false, "INVALID_ROUND_CONTROL");
                if (Runtime.State?.CurrentRoundKey != envelope.RoundKey || string.IsNullOrWhiteSpace(envelope.RoundKey))
                    return new(false, "ROUND_MISMATCH");
                var settled = await SettleRoundAsync(envelope.RoundKey, outcome.Value);
                return settled.Counted ? new(true) : new(true, "DUPLICATE_ROUND");
            default:
                return new(false, "UNKNOWN_RUNTIME_ACTION");
        }
    }

    public Task<RuntimeOperationResult> OnRoundStartAsync(string roundKey) =>
        TransitionAsync(() => BeginRoundAsync(roundKey));

    private async Task<RuntimeOperationResult> BeginRoundAsync(
        string roundKey, bool activate = false, bool running = true)
    {
        var round = Runtime.BeginRound(roundKey);
        if (!round.Ok) return round;
        var duplicate = round.Code == "DUPLICATE_ROUND";
        var state = Runtime.State!;
        var pending = _interruptedStart;
        var retry = pending?.State == state && pending?.Round == roundKey;
        if (activate && running && duplicate && !retry) return round;
        var startHud = activate || retry && pending?.Activate == true;

        // BeginRound already mutated live seats. Resume only unfinished writes,
        // never reset seats or replace a completed checkpoint on retry.
        if (!duplicate || retry && pending?.NeedsCheckpoint == true)
        {
            _interruptedStart = (state, roundKey, true, startHud);
            await SaveRoundCheckpointAsync(roundKey);
        }
        if (!duplicate || retry || activate)
            _interruptedStart = (state, roundKey, false, startHud);
        await SaveCurrentNowAsync();
        _interruptedStart = null;
        if (startHud) Hud.Start();
        return activate || retry ? new(true) : round;
    }

    private async Task<RuntimeOperationResult> QueueSubstitutionAsync(string seatId, string steamId)
    {
        var seat = Runtime.State?.Seats.GetValueOrDefault(seatId);
        var previous = seat?.PendingSubstituteSteamId;
        var result = Runtime.QueueSubstitution(seatId, steamId);
        if (!result.Ok) return result;
        try
        {
            await SaveCurrentNowAsync();
            return result;
        }
        catch
        {
            seat!.PendingSubstituteSteamId = previous;
            throw;
        }
    }

    public Task<RoundSettlementResult> OnRoundCompletedAsync(string roundKey, RoundOutcome outcome) =>
        TransitionAsync(() => SettleRoundAsync(roundKey, outcome));

    private async Task<RoundSettlementResult> SettleRoundAsync(string roundKey, RoundOutcome outcome)
    {
        var state = Runtime.State;
        if (state is null) return new(false);
        var charges = state.Seats.Values.Select(seat => (Seat: seat, seat.Charge)).ToArray();
        var result = Runtime.CompleteRound(roundKey, outcome);
        if (!result.Counted) return result;
        try
        {
            await _persistence.SaveNowAsync(state);
            return result;
        }
        catch
        {
            // The adapter ends active skills only after a successful settlement.
            // Leave the original seats bound and allow the same event to retry.
            state.SettledRounds.Remove(roundKey);
            foreach (var (seat, charge) in charges) Runtime.Charges.Restore(seat, charge);
            throw;
        }
    }

    public async Task<DeathSettlementResult> OnDeathAsync(string lifeKey, string victimSeatId, string? attackerSeatId)
    {
        var result = Runtime.RecordDeath(lifeKey, victimSeatId, attackerSeatId);
        if (result.Counted && Runtime.State is { } state)
        {
            _persistence.Schedule(state);
            var now = DateTimeOffset.UtcNow;
            Hud.SetPrompt(victimSeatId, ChargeMessage("死亡", result.VictimGain), now);
            if (attackerSeatId is not null && result.AttackerGain is { } gained)
                Hud.SetPrompt(attackerSeatId, ChargeMessage("击杀敌人", gained), now);
        }
        await Task.CompletedTask;
        return result;
    }

    private static string ChargeMessage(string action, int gained) =>
        gained > 0 ? $"{action}，充能 +{gained}" : $"{action}，充能已满";

    public Task FlushNowAsync() => SaveCurrentNowAsync();

    public Task CreateCheckpointAsync(string checkpointId) => Runtime.State is { } state
        ? _persistence.SaveCheckpointAsync(checkpointId, state)
        : Task.FromException(new InvalidOperationException("当前没有可保存的异能运行时。"));

    public void ScheduleCurrent()
    {
        if (Runtime.State is { } state) _persistence.Schedule(state);
    }

    public Task ClearAsync() => TransitionAsync(ClearCoreAsync);

    private async Task<RuntimeOperationResult> ClearCoreAsync()
    {
        await _persistence.DeleteAsync();
        Hud.Stop();
        Movement.ClearAll();
        Runtime.Stop();
        _interruptedStart = null;
        return new(true);
    }

    private RuntimeOperationResult ValidateCurrentIdentity(AbilityRuntimeIdentity identity, bool allowUnstartedStop)
    {
        var state = Runtime.State;
        return state is not null
            && state.MatchId == identity.MatchId
            && state.Revision == identity.Revision
            && state.ContentDigest == identity.ContentDigest
            && (state.RuntimeEpoch == identity.RuntimeEpoch
                || (allowUnstartedStop && state.Lifecycle == AbilityRuntimeLifecycle.Armed
                    && state.RuntimeEpoch == 0 && identity.RuntimeEpoch > 0))
            ? new(true)
            : new(false, "IDENTITY_MISMATCH", "运行时命令不属于当前已确认比赛。");
    }

    private async Task<RuntimeOperationResult> RestoreCheckpointAsync(AbilityRuntimeEnvelope envelope)
    {
        var current = Runtime.State;
        if (current is null) return new(false, "RUNTIME_NOT_RUNNING");
        if (current.MatchId != envelope.MatchId
            || current.Revision != envelope.Revision
            || current.ContentDigest != envelope.ContentDigest
            || envelope.RuntimeEpoch <= current.RuntimeEpoch)
            return new(false, "IDENTITY_MISMATCH", "恢复命令不属于当前比赛的新 epoch。");
        if (string.IsNullOrWhiteSpace(envelope.CheckpointId) || string.IsNullOrWhiteSpace(envelope.RoundKey))
            return new(false, "INVALID_RESTORE_COMMAND");

        var restored = await _persistence.LoadCheckpointAsync(
            envelope.CheckpointId,
            new AbilityRuntimeIdentity(envelope.MatchId, envelope.Revision, envelope.ContentDigest, 0));
        if (restored is null) return new(false, "CHECKPOINT_NOT_FOUND");
        if (restored.SettledRounds.Contains(envelope.RoundKey)) return new(false, "STALE_ROUND");
        restored.RuntimeEpoch = envelope.RuntimeEpoch;
        restored.Lifecycle = AbilityRuntimeLifecycle.Running;
        restored.CurrentRoundKey = null;
        var candidate = new AbilityMatchRuntime(_catalog);
        candidate.Restore(restored);
        var round = candidate.BeginRound(envelope.RoundKey);
        if (!round.Ok) return round;
        await _persistence.SaveNowAsync(restored);
        Runtime.Restore(restored);
        _interruptedStart = null;
        Movement.ClearAll();
        Hud.Start();
        return new(true);
    }

    private Task SaveCurrentNowAsync() => Runtime.State is { } state
        ? _persistence.SaveNowAsync(state)
        : Task.CompletedTask;

    private Task SaveRoundCheckpointAsync(string roundKey)
    {
        var checkpointId = roundKey.Split(':', StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
        return Runtime.State is { } state && !string.IsNullOrWhiteSpace(checkpointId)
            ? _persistence.SaveCheckpointAsync(checkpointId, state)
            : Task.FromException(new InvalidOperationException("权威回合标识不能生成检查点。"));
    }
}
