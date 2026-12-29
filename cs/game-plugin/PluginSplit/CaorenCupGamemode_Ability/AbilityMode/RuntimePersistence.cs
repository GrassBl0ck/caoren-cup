using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Caoren.AbilityMode;

public sealed class RuntimePersistence : IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    private readonly string _path;
    private readonly string _checkpointDirectory;
    private readonly string _stoppingDirectory;
    private readonly AbilityDefinitionCatalog _catalog;
    private readonly TimeSpan _writeDelay;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private AbilitySyncConfig? _confirmedConfig;
    private bool _deleted;
    private CancellationTokenSource? _pendingCancellation;
    private Task _pendingWrite = Task.CompletedTask;
    public int CompletedWriteCount { get; private set; }

    public RuntimePersistence(
        string path,
        AbilityDefinitionCatalog catalog,
        TimeSpan? writeDelay = null)
    {
        _path = path;
        _checkpointDirectory = path + ".checkpoints";
        _stoppingDirectory = _checkpointDirectory + ".stopping";
        RecoverInterruptedStop();
        _catalog = catalog;
        _writeDelay = writeDelay ?? TimeSpan.FromSeconds(0.5);
    }

    public void Schedule(AbilityMatchState state)
    {
        var snapshot = Capture(state);
        lock (_gate)
        {
            _pendingCancellation?.Cancel();
            _pendingCancellation?.Dispose();
            _pendingCancellation = new CancellationTokenSource();
            var token = _pendingCancellation.Token;
            _pendingWrite = DelayedWriteAsync(snapshot, token);
        }
    }

    public void SetConfirmedConfig(AbilitySyncConfig config)
    {
        _confirmedConfig = CloneConfig(config);
        _deleted = false;
    }

    internal Task CommitAsync(AbilitySyncConfig config, AbilityMatchState? state) =>
        WriteAtomicAsync(state is null ? null : Capture(state), CancellationToken.None, CloneConfig(config));

    public async Task SaveConfirmedConfigAsync(AbilitySyncConfig config)
    {
        await _writeGate.WaitAsync();
        try
        {
            var existing = await ReadFileAsync();
            var runtime = existing.Runtime is { } saved && saved.MatchId == config.MatchId
                && saved.Revision == config.Revision && saved.ContentDigest == config.ContentDigest
                ? saved : null;
            await WriteLockedAsync(runtime, CancellationToken.None, CloneConfig(config));
        }
        finally { _writeGate.Release(); }
    }

    public async Task<AbilitySyncConfig?> LoadConfirmedConfigAsync()
    {
        await _writeGate.WaitAsync();
        try
        {
            var loaded = await ReadFileAsync();
            if (loaded.Config is null) return null;
            SetConfirmedConfig(loaded.Config);
            return CloneConfig(loaded.Config);
        }
        finally { _writeGate.Release(); }
    }

    public async Task SaveNowAsync(AbilityMatchState state)
    {
        CancellationTokenSource? cancellation;
        lock (_gate)
        {
            cancellation = _pendingCancellation;
            _pendingCancellation = null;
        }
        cancellation?.Cancel();
        cancellation?.Dispose();
        await WriteAtomicAsync(Capture(state), CancellationToken.None);
    }

    public Task WaitForPendingWriteAsync()
    {
        lock (_gate) return _pendingWrite;
    }

    public async Task<AbilityMatchState?> LoadAsync(AbilityRuntimeIdentity expected)
    {
        if (!File.Exists(_path)) return null;
        var loaded = await ReadFileAsync();
        var snapshot = loaded.Runtime;
        if (snapshot is null || snapshot.SchemaVersion != 1 || snapshot.MatchId != expected.MatchId
            || snapshot.Revision != expected.Revision || snapshot.ContentDigest != expected.ContentDigest
            || expected.RuntimeEpoch > 0 && snapshot.RuntimeEpoch != expected.RuntimeEpoch)
            return null;
        return BuildState(snapshot);
    }

    public async Task SaveCheckpointAsync(string checkpointId, AbilityMatchState state)
    {
        var path = CheckpointPath(checkpointId);
        Directory.CreateDirectory(_checkpointDirectory);
        var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var json = JsonSerializer.Serialize(Capture(state), JsonOptions);
            await File.WriteAllTextAsync(temporaryPath, json, new UTF8Encoding(false));
            await PublishAsync(temporaryPath, path, CancellationToken.None);
        }
        finally
        {
            if (File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }

    public async Task<AbilityMatchState?> LoadCheckpointAsync(string checkpointId, AbilityRuntimeIdentity expected)
    {
        var path = CheckpointPath(checkpointId);
        if (!File.Exists(path)) return null;
        try
        {
            var json = await ReadSnapshotAsync(path);
            var snapshot = JsonSerializer.Deserialize<RuntimeSnapshot>(json, JsonOptions);
            if (snapshot is null || snapshot.SchemaVersion != 1
                || snapshot.MatchId != expected.MatchId
                || snapshot.Revision != expected.Revision
                || snapshot.ContentDigest != expected.ContentDigest)
                return null;
            return BuildState(snapshot);
        }
        catch
        {
            return null;
        }
    }

    private AbilityMatchState? BuildState(RuntimeSnapshot snapshot)
    {
        if (snapshot.Seats is not { Count: > 0 } || snapshot.SettledLives is null || snapshot.SettledRounds is null)
            return null;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var seat in snapshot.Seats)
        {
            if (seat is null || string.IsNullOrWhiteSpace(seat.SeatId) || !ids.Add(seat.SeatId)
                || string.IsNullOrWhiteSpace(seat.AbilityId) || !_catalog.TryGet(seat.AbilityId, out _)
                || string.IsNullOrWhiteSpace(seat.CurrentSteamId) || seat.CrossRoundState is null
                || seat.RoundTemporaryState is null || seat.RecoverableUntil is null)
                return null;
        }

        var config = new AbilitySyncConfig
        {
            ProtocolVersion = 1,
            SyncId = snapshot.SyncId,
            MatchId = snapshot.MatchId,
            Revision = snapshot.Revision,
            CatalogVersion = snapshot.CatalogVersion,
            AbilityModeEnabled = true,
            ContentDigest = snapshot.ContentDigest,
            Seats = snapshot.Seats.Select(seat => new AbilitySyncSeat
            {
                PlayerId = seat.SeatId,
                SteamId = seat.CurrentSteamId,
                RosterTeam = seat.RosterTeam,
                InitialSide = seat.InitialSide,
                AbilityId = seat.AbilityId,
            }).ToList(),
        };
        var state = new AbilityMatchState(config, _catalog)
        {
            Lifecycle = snapshot.Lifecycle,
            CurrentRoundKey = snapshot.CurrentRoundKey,
            RuntimeEpoch = snapshot.RuntimeEpoch,
        };
        if (snapshot.Purchases is { } purchases)
        {
            foreach (var (id, count) in purchases)
            {
                if (count < 0 || count >= (int.MaxValue - 1000) / 500) return null;
                state.Purchases[id] = count;
            }
        }
        foreach (var saved in snapshot.Seats)
        {
            var seat = state.Seats[saved.SeatId];
            if (snapshot.Purchases is null && saved.ChargePurchasedThisRound)
                state.Purchases[saved.CurrentSteamId] = 1;
            seat.SetCharge(saved.Charge);
            seat.RestorePerRoundFlags(saved.AbilityUsedThisRound, saved.ChargePurchasedThisRound);
            seat.IsConnected = saved.IsConnected;
            seat.IsAlive = saved.IsAlive;
            seat.PendingSubstituteSteamId = saved.PendingSubstituteSteamId;
            seat.LifeSequence = saved.LifeSequence;
            seat.CurrentLifeKey = saved.CurrentLifeKey;
            Copy(saved.CrossRoundState, seat.CrossRoundState);
            Copy(saved.RoundTemporaryState, seat.RoundTemporaryState);
            Copy(saved.RecoverableUntil, seat.RecoverableUntil);
        }
        state.SettledLives.UnionWith(snapshot.SettledLives);
        state.SettledRounds.UnionWith(snapshot.SettledRounds);
        return state;
    }

    public async Task DeleteAsync()
    {
        Task pending;
        await _writeGate.WaitAsync();
        try
        {
            DeleteMatchFiles();
            _confirmedConfig = null;
            _deleted = true;
            lock (_gate)
            {
                _pendingCancellation?.Cancel();
                _pendingCancellation?.Dispose();
                _pendingCancellation = null;
                pending = _pendingWrite;
                _pendingWrite = Task.CompletedTask;
            }
        }
        finally
        {
            _writeGate.Release();
        }

        // Drain the cancelled timer after releasing the write gate. A prior
        // I/O failure is superseded by successful deletion of that match.
        try { await pending; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    // The main file decides whether an interrupted stop committed. Never
    // reattach a retired set of checkpoints to a newly created match.
    private void RecoverInterruptedStop()
    {
        if (!Directory.Exists(_stoppingDirectory)) return;
        if (File.Exists(_path) && !Directory.Exists(_checkpointDirectory))
            Directory.Move(_stoppingDirectory, _checkpointDirectory);
        else
            Directory.Move(_stoppingDirectory, _stoppingDirectory + "." + Guid.NewGuid().ToString("N"));
    }

    private void DeleteMatchFiles()
    {
        RecoverInterruptedStop();
        var staged = Directory.Exists(_checkpointDirectory);
        if (staged)
        {
            try { Directory.Move(_checkpointDirectory, _stoppingDirectory); }
            catch (UnauthorizedAccessException error)
            {
                throw new IOException("无法暂存回合检查点，请稍后重试停止。", error);
            }
        }

        try { File.Delete(_path); }
        catch
        {
            if (staged) Directory.Move(_stoppingDirectory, _checkpointDirectory);
            throw;
        }

        // Only the directory we moved above belongs to this cleanup. Once
        // the main file is gone, a cleanup failure must not resurrect a match.
        if (!staged) return;
        try { Directory.Delete(_stoppingDirectory, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"[草台杯] 异能运行时已停止，旧检查点清理失败：{error.Message}");
        }
    }

    private async Task DelayedWriteAsync(RuntimeSnapshot snapshot, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(_writeDelay, cancellationToken);
            await WriteAtomicAsync(snapshot, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    // A Windows reader can briefly prevent rename after the temp file has been
    // flushed. Retry only the atomic publish, never truncate the previous save.
    internal static async Task PublishAsync(string temporaryPath, string path, CancellationToken token)
    {
        for (int attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                File.Move(temporaryPath, path, overwrite: true);
                return;
            }
            catch (Exception error) when (OperatingSystem.IsWindows() && attempt < 3
                    && error is IOException or UnauthorizedAccessException
                    && (error.HResult & 0xffff) is 5 or 32 or 33)
            {
                await Task.Delay(8 << attempt, token).ConfigureAwait(false);
            }
        }
    }

    private static async Task<string> ReadSnapshotAsync(string path)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.Read | FileShare.Delete, 4096, FileOptions.Asynchronous);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return await reader.ReadToEndAsync();
    }

    private async Task WriteAtomicAsync(RuntimeSnapshot? snapshot, CancellationToken cancellationToken, AbilitySyncConfig? newConfig = null)
    {
        await _writeGate.WaitAsync(cancellationToken);
        try { await WriteLockedAsync(snapshot, cancellationToken, newConfig); }
        finally { _writeGate.Release(); }
    }

    private async Task WriteLockedAsync(RuntimeSnapshot? snapshot, CancellationToken cancellationToken, AbilitySyncConfig? newConfig)
    {
        if (newConfig is null && (_deleted || snapshot?.Lifecycle == AbilityRuntimeLifecycle.Stopped)) return;
        string? temporaryPath = null;
        try
        {
            // A pending save from the old round may still be queued. Check under
            // the same gate as publication, so a failed commit keeps that save.
            if (newConfig is null && snapshot is not null && _confirmedConfig is { } current
                && (!current.AbilityModeEnabled || current.MatchId != snapshot.MatchId
                    || current.Revision != snapshot.Revision || current.ContentDigest != snapshot.ContentDigest))
                return;

            var directory = Path.GetDirectoryName(_path) ?? throw new InvalidOperationException("运行时路径缺少目录。");
            Directory.CreateDirectory(directory);
            temporaryPath = $"{_path}.{Guid.NewGuid():N}.tmp";
            var config = newConfig ?? _confirmedConfig
                ?? (snapshot is not null ? BuildConfig(snapshot) : throw new InvalidOperationException("缺少已确认异能配置。"));
            var json = JsonSerializer.Serialize(new AbilityModeFile(2, config, snapshot), JsonOptions);
            await File.WriteAllTextAsync(temporaryPath, json, new UTF8Encoding(false), cancellationToken);
            await PublishAsync(temporaryPath, _path, cancellationToken);
            if (newConfig is not null)
            {
                _confirmedConfig = newConfig;
                _deleted = false;
                // A -> B -> A can reuse the same identity before the old timer fires.
                // Invalidate its snapshot only after publication succeeds.
                lock (_gate) _pendingCancellation?.Cancel();
            }
            CompletedWriteCount++;
        }
        finally
        {
            if (temporaryPath is not null && File.Exists(temporaryPath)) File.Delete(temporaryPath);
        }
    }

    private async Task<(AbilitySyncConfig? Config, RuntimeSnapshot? Runtime)> ReadFileAsync()
    {
        if (!File.Exists(_path)) return (null, null);
        try
        {
            var json = await ReadSnapshotAsync(_path);
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.TryGetProperty("schemaVersion", out _))
            {
                var file = JsonSerializer.Deserialize<AbilityModeFile>(json, JsonOptions);
                return file is null || file.SchemaVersion != 2 ? (null, null) : (file.SyncConfig, file.Runtime);
            }
            var legacy = JsonSerializer.Deserialize<AbilitySyncConfig>(json, JsonOptions);
            return (legacy, null);
        }
        catch
        {
            return (null, null);
        }
    }

    private static RuntimeSnapshot Capture(AbilityMatchState state) => new(
        1,
        string.Empty,
        state.MatchId,
        state.Revision,
        state.CatalogVersion,
        state.ContentDigest,
        state.RuntimeEpoch,
        state.Lifecycle,
        state.CurrentRoundKey,
        state.Seats.Values.Select(seat => new RuntimeSeatSnapshot(
            seat.SeatId,
            seat.CurrentSteamId,
            seat.RosterTeam,
            seat.InitialSide,
            seat.AbilityId,
            seat.Charge,
            seat.AbilityUsedThisRound,
            seat.ChargePurchasedThisRound,
            seat.IsConnected,
            seat.IsAlive,
            seat.PendingSubstituteSteamId,
            seat.LifeSequence,
            seat.CurrentLifeKey,
            new(seat.CrossRoundState, StringComparer.Ordinal),
            new(seat.RoundTemporaryState, StringComparer.Ordinal),
            new(seat.RecoverableUntil, StringComparer.Ordinal))).ToList(),
        [.. state.SettledLives],
        [.. state.SettledRounds],
        new(state.Purchases, StringComparer.Ordinal));

    private static AbilitySyncConfig BuildConfig(RuntimeSnapshot snapshot) => new()
    {
        ProtocolVersion = 1,
        SyncId = snapshot.SyncId,
        MatchId = snapshot.MatchId,
        Revision = snapshot.Revision,
        CatalogVersion = snapshot.CatalogVersion,
        AbilityModeEnabled = true,
        ContentDigest = snapshot.ContentDigest,
        Seats = snapshot.Seats.Select(seat => new AbilitySyncSeat
        {
            PlayerId = seat.SeatId,
            SteamId = seat.CurrentSteamId,
            RosterTeam = seat.RosterTeam,
            InitialSide = seat.InitialSide,
            AbilityId = seat.AbilityId,
        }).ToList(),
    };

    private static AbilitySyncConfig CloneConfig(AbilitySyncConfig config) => config with
    {
        BannedAbilityIds = [.. config.BannedAbilityIds],
        Seats = [.. config.Seats.Select(seat => seat with { })],
    };

    private static void Copy<T>(Dictionary<string, T> source, Dictionary<string, T> target)
    {
        target.Clear();
        foreach (var pair in source) target[pair.Key] = pair.Value;
    }

    private string CheckpointPath(string checkpointId)
    {
        if (string.IsNullOrWhiteSpace(checkpointId)
            || checkpointId.Length > 64
            || checkpointId.Contains("..", StringComparison.Ordinal)
            || !Regex.IsMatch(checkpointId, "^[a-zA-Z0-9][a-zA-Z0-9._-]*$"))
            throw new ArgumentException("Checkpoint ID is unsafe.", nameof(checkpointId));
        return Path.Combine(_checkpointDirectory, checkpointId + ".json");
    }

    public async ValueTask DisposeAsync()
    {
        CancellationTokenSource? cancellation;
        lock (_gate)
        {
            cancellation = _pendingCancellation;
            _pendingCancellation = null;
        }
        cancellation?.Cancel();
        cancellation?.Dispose();
        await WaitForPendingWriteAsync();
        _writeGate.Dispose();
    }

    private sealed record RuntimeSnapshot(
        int SchemaVersion,
        string SyncId,
        string MatchId,
        int Revision,
        string CatalogVersion,
        string ContentDigest,
        long RuntimeEpoch,
        AbilityRuntimeLifecycle Lifecycle,
        string? CurrentRoundKey,
        List<RuntimeSeatSnapshot> Seats,
        List<string> SettledLives,
        List<string> SettledRounds,
        Dictionary<string, int>? Purchases = null);

    private sealed record AbilityModeFile(
        int SchemaVersion,
        AbilitySyncConfig SyncConfig,
        RuntimeSnapshot? Runtime);

    private sealed record RuntimeSeatSnapshot(
        string SeatId,
        string CurrentSteamId,
        string RosterTeam,
        string InitialSide,
        string AbilityId,
        int Charge,
        bool AbilityUsedThisRound,
        bool ChargePurchasedThisRound,
        bool IsConnected,
        bool IsAlive,
        string? PendingSubstituteSteamId,
        int LifeSequence,
        string? CurrentLifeKey,
        Dictionary<string, string> CrossRoundState,
        Dictionary<string, string> RoundTemporaryState,
        Dictionary<string, DateTimeOffset> RecoverableUntil);
}
