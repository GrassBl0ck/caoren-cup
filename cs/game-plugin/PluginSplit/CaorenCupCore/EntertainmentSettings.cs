using System.Text.Json;
using System.Text.Json.Serialization;
using CaorenCup.Contracts;

namespace CaorenCup.Core;

public sealed partial class GameModeRuntime : ISharedEntertainmentSettings
{
    // The directory belongs to this installation of Core, never to a room, account or map.
    internal string? EntertainmentDirectory { get; init; }
    private readonly string _settingsInstance = Guid.NewGuid().ToString("N");
    private readonly Dictionary<string, ModeSettings> _settings = new();
    private sealed record ModeSettings(ICaorenCupGameModeProvider Provider,
        Dictionary<string, string> Overrides, IReadOnlyDictionary<string, string> Panel);

    private static readonly JsonSerializerOptions FileFormat = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        WriteIndented = true
    };
    private sealed record SettingsFile(int Version, string Mode, Dictionary<string, string> Overrides);

    private static bool Shared(ICaorenCupGameModeProvider provider) =>
        provider is IEntertainmentOptions && provider.Descriptor.Id is "random" or "chaos";

    private sealed record ReadFailure(ICaorenCupGameModeProvider Provider, long RetryAt, byte[]? Original, string Message)
    {
        public bool Recoverable => Original is not null;
    }
    private readonly Dictionary<string, ReadFailure> _settingsErrors = new();
    private volatile TaskCompletionSource<GameModeResult>? _settingsWrite;
    internal Action<Action> DispatchSettings { get; init; } = action => action();
    internal TimeSpan SettingsTimeout { get; init; } = TimeSpan.FromSeconds(12);
    internal Action<FileStream> FlushSettings { get; init; } = stream => stream.Flush(flushToDisk: true);

    private static GameModeResult SettingsBusy() => GameModeResult.Fail("玩法设置正在保存，请稍后重试。");

    public EntertainmentSnapshot ReadEntertainment()
    {
        var modes = new Dictionary<string, IReadOnlyDictionary<string, string>>();
        var recovery = new List<string>();
        foreach (var id in new[] { "random", "chaos" })
        {
            var provider = CaorenCupGameModeRegistry.Find(id);
            if (provider?.Descriptor.Available != true || !Shared(provider)) continue;
            var settings = SettingsFor(provider);
            if (settings is not null) modes[id] = settings.Panel;
            else if (_settingsErrors[id].Recoverable) recovery.Add(id);
        }
        return new(_settingsInstance, _state.Revision, modes) { RecoveryModes = recovery.ToArray() };
    }

    private ModeSettings? SettingsFor(ICaorenCupGameModeProvider provider)
    {
        var id = provider.Descriptor.Id;
        if (_settings.TryGetValue(id, out var cached) && ReferenceEquals(cached.Provider, provider)) return cached;
        if (_settingsErrors.TryGetValue(id, out var fault) && ReferenceEquals(fault.Provider, provider) &&
            (Environment.TickCount64 < fault.RetryAt || _settingsWrite is not null)) return null;

        byte[]? original = null;
        try
        {
            var defaults = ResolveSettings(provider, new());
            var resolved = defaults;
            if (EntertainmentDirectory is not null)
            {
                try
                {
                    original = File.ReadAllBytes(Path.Combine(EntertainmentDirectory, id + ".json"));
                    var json = original.AsSpan();
                    if (json.StartsWith(System.Text.Encoding.UTF8.Preamble)) json = json[System.Text.Encoding.UTF8.Preamble.Length..];
                    var file = JsonSerializer.Deserialize<SettingsFile>(json, FileFormat);
                    if (file is not { Version: 1, Overrides: not null } || file.Mode != id)
                        throw new InvalidDataException("玩法设置文件版本或模式不匹配。");
                    resolved = ResolveSettings(provider, file.Overrides);
                }
                catch (FileNotFoundException) when (original is null) { }
                catch (DirectoryNotFoundException) when (original is null) { }
            }
            if (_settingsErrors.Remove(id)) RefreshRepairedSettings(resolved);
            return _settings[id] = resolved;
        }
        catch (Exception ex)
        {
            var message = original is not null
                ? $"本服已保存的设置损坏或有失效项目。管理员可在赛前用 /{id} reset 备份原件并恢复服主配置。"
                : "无法读取服主配置或设置目录，请服主检查后重试。";
            _settingsErrors[id] = new(provider, Environment.TickCount64 + 30_000, original, message);
            LogSettingsError($"读取 {id} 设置失败：{ex.Message}");
            return null;
        }
    }

    private void RefreshRepairedSettings(ModeSettings settings)
    {
        if (_state.Lifecycle != GameModeLifecycleState.Lobby) return;
        _state = _state with { Revision = _state.Revision + 1 };
        if (!ReferenceEquals(settings.Provider, _activeProvider) || _state.CvarOverrides is not null) return;
        foreach (var (key, value) in settings.Panel) _overrides[key] = value;
        _state = _state with { CvarOverrides = settings.Panel, Error = null };
    }

    private static ModeSettings ResolveSettings(ICaorenCupGameModeProvider provider, Dictionary<string, string> saved)
    {
        var id = provider.Descriptor.Id;
        var settings = (IEntertainmentOptions)provider;
        var panel = provider.Descriptor.Cvars.Where(d => d.Name.StartsWith($"css_{id}_", StringComparison.Ordinal))
            .ToDictionary(d => d.Name, d => d.DefaultValue);
        foreach (var (key, value) in settings.OwnerDefaults().Concat(saved))
        {
            if (!panel.ContainsKey(key) || string.IsNullOrEmpty(value))
                throw new InvalidDataException("存在未知或空的玩法设置。");
            // The room validator accepts only canonical decimal components (including weights).
            if (value.Split('.').Any(part => part.Length > 1 && part[0] == '0' && char.IsAsciiDigit(part[1])))
                throw new InvalidDataException("玩法参数中的数字不能包含前导零。");
            panel[key] = value;
        }
        var validation = GameModeCvarValidator.Validate(provider.Descriptor, panel, webSource: true);
        if (validation.Success) validation = settings.ValidateOverrides(panel);
        if (!validation.Success) throw new InvalidDataException(validation.Message);
        return new(provider, saved, panel.AsReadOnly());
    }

    public GameModeResult ResetEntertainment(string modeId)
    {
        if (_settingsWrite is not null) return SettingsBusy();
        if (_disposed || CaorenCupMatchAuthority.IsOwnedByAnother(this) || CaorenCupPracticeState.IsPracticeActive ||
            _state.Lifecycle is not (GameModeLifecycleState.Lobby or GameModeLifecycleState.Stopped))
            return GameModeResult.Fail("只能在赛前恢复服主配置。");
        var provider = CaorenCupGameModeRegistry.Find(modeId);
        if (provider?.Descriptor.Available != true || !Shared(provider) ||
            (_state.ModeId is not null && _state.ModeId != modeId && _state.Lifecycle != GameModeLifecycleState.Stopped))
            return GameModeResult.Fail("请先停止其他模式，再恢复指定的娱乐模式。");

        // A damaged file blocks normal selection. Only the explicit reset may bypass it.
        var wasBroken = _settingsErrors.ContainsKey(modeId);
        if (SettingsFor(provider) is null)
        {
            if (!_settingsErrors[modeId].Recoverable) return GameModeResult.Fail(_settingsErrors[modeId].Message);
            return UpdateSettings(provider, new Dictionary<string, string>(), true, null);
        }
        if (wasBroken) return GameModeResult.Fail("设置文件已变化，请重新核对后再操作。");
        if (_state.ModeId != modeId || _state.Lifecycle != GameModeLifecycleState.Lobby)
            return GameModeResult.Fail("请在赛前选择要恢复的娱乐模式。");
        return SetOverrides(modeId, new Dictionary<string, string>(), false, reset: true);
    }

    private GameModeResult UpdateSettings(ICaorenCupGameModeProvider provider,
        IReadOnlyDictionary<string, string> options, bool reset, int? warmupSeconds)
    {
        var id = provider.Descriptor.Id;
        var current = SettingsFor(provider);
        if (current is null && (!reset || !_settingsErrors[id].Recoverable))
            return GameModeResult.Fail(_settingsErrors[id].Message);

        var saved = reset ? new Dictionary<string, string>() : new Dictionary<string, string>(current!.Overrides);
        var keys = new HashSet<string>();
        foreach (var (name, value) in options)
        {
            var key = name.ToLowerInvariant();
            if (!current!.Panel.ContainsKey(key)) continue;
            if (!keys.Add(key)) return GameModeResult.Fail("玩法参数重复。");
            saved[key] = value;
        }
        if (keys.Count == 0 && !reset) return ApplyOverrides(options, options, warmupSeconds, false);

        ModeSettings next;
        try { next = ResolveSettings(provider, saved); }
        catch (InvalidDataException ex) { return GameModeResult.Fail(ex.Message); }
        catch (Exception ex)
        {
            LogSettingsError($"读取 {id} 服主配置失败：{ex.Message}");
            return GameModeResult.Fail("无法读取服主配置，未修改已保存的设置。");
        }

        var patch = new Dictionary<string, string>(options);
        var changed = next.Panel.Where(pair => current is null || pair.Value != current.Panel[pair.Key])
            .ToDictionary(pair => pair.Key, pair => pair.Value);
        foreach (var (name, value) in patch)
            if (!next.Panel.ContainsKey(name.ToLowerInvariant())) changed[name] = value;

        GameModeResult Publish()
        {
            _settingsErrors.Remove(id);
            _settings[id] = next;
            try
            {
                GameModeResult result;
                if (_state.ModeId == id && ReferenceEquals(_activeProvider, provider))
                {
                    foreach (var (key, value) in next.Panel) _overrides[key] = value;
                    result = ApplyOverrides(patch, changed, warmupSeconds, reset);
                }
                else
                {
                    _state = _state with { Revision = _state.Revision + 1 };
                    var message = $"{provider.Descriptor.DisplayName}已恢复服主配置，下次开赛起生效。";
                    (AnnounceSettings ?? _notify)(message);
                    result = GameModeResult.Ok(message);
                }
                return result with { Entertainment = ReadEntertainment() };
            }
            catch (Exception ex)
            {
                // A notification failure cannot undo an already committed replacement.
                LogSettingsError($"玩法设置已保存，发布通知失败：{ex.Message}");
                return GameModeResult.Ok("玩法设置已保存，公示失败，请核对设置。") with
                {
                    Entertainment = new(_settingsInstance, _state.Revision,
                        _settings.ToDictionary(pair => pair.Key, pair => pair.Value.Panel))
                    { RecoveryModes = _settingsErrors.Where(pair => pair.Value.Recoverable).Select(pair => pair.Key).ToArray() }
                };
            }
        }

        // Compare the actual override set, not just effective values: an explicit
        // override equal to today's owner default still needs to survive future edits.
        if (EntertainmentDirectory is null || (current is not null && current.Overrides.Count == saved.Count &&
            saved.All(pair => current.Overrides.GetValueOrDefault(pair.Key) == pair.Value))) return Publish();

        // One writer per Core. Reject competing edits and starts until the game-thread
        // callback publishes the complete immutable snapshot (or returns a failure).
        var completion = new TaskCompletionSource<GameModeResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _settingsWrite = completion;
        var file = new SettingsFile(1, id, saved);
        var original = current is null ? _settingsErrors[id].Original : null;
        _ = WriteSettingsAsync(EntertainmentDirectory, file, original, provider, completion, Publish);
        return GameModeResult.Fail("玩法设置正在保存。") with { Pending = true, Completion = completion.Task };
    }

    private void LogSettingsError(string message)
    {
        try { LogWarmup(message); }
        catch (Exception) { /* A logging failure must not strand a save or cause another write. */ }
    }

    private async Task WriteSettingsAsync(string directory, SettingsFile file, byte[]? original,
        ICaorenCupGameModeProvider provider, TaskCompletionSource<GameModeResult> completion, Func<GameModeResult> publish)
    {
        var revision = _state.Revision;
        var path = Path.Combine(directory, file.Mode + ".json");
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var started = System.Diagnostics.Stopwatch.StartNew();
        var claimed = 0;
        var created = false;

        void Finish(GameModeResult result)
        {
            if (ReferenceEquals(_settingsWrite, completion)) _settingsWrite = null;
            completion.TrySetResult(result);
        }

        void Expire()
        {
            if (Interlocked.Exchange(ref claimed, 1) == 0)
                Finish(GameModeResult.Fail("保存玩法设置超时，已保留原设置。"));
        }

        void Commit()
        {
            if (started.Elapsed >= SettingsTimeout) { Expire(); return; }
            if (Interlocked.Exchange(ref claimed, 1) != 0) return;
            var replaced = false;
            try
            {
                if (_disposed || completion.Task.IsCompleted || !ReferenceEquals(_settingsWrite, completion) ||
                    _state.Revision != revision ||
                    !ReferenceEquals(CaorenCupGameModeRegistry.Find(file.Mode), provider) ||
                    CaorenCupMatchAuthority.IsOwnedByAnother(this) || CaorenCupPracticeState.IsPracticeActive)
                {
                    Finish(GameModeResult.Fail("模式或房间已变化，未保存设置。"));
                    return;
                }
                // Flush happened on the worker. Only the atomic name swap belongs
                // inside the game-thread revision check and publication boundary.
                if (original is not null)
                {
                    if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(original))
                    {
                        _settingsErrors.Remove(file.Mode);
                        if (SettingsFor(provider) is { } repaired) RefreshRepairedSettings(repaired);
                        else _state = _state with { Revision = _state.Revision + 1 };
                        Finish(GameModeResult.Fail("设置文件已被外部修改，保留现有内容，请刷新后核对。"));
                        return;
                    }
                    File.Replace(temporary, path, path + ".corrupt-" + Guid.NewGuid().ToString("N") + ".bak");
                }
                else File.Move(temporary, path, overwrite: true);
                created = false;
                replaced = true;
                Finish(publish());
            }
            catch (Exception ex)
            {
                LogSettingsError($"提交 {file.Mode} 设置失败：{ex.Message}");
                Finish(replaced ? GameModeResult.Ok("玩法设置已保存，请重新核对。")
                    : GameModeResult.Fail("玩法设置未保存，请检查配置和数据目录。"));
            }
        }

        // Start the clock before queuing IO. A slow worker owns only its unique
        // temporary file after expiry, even if another edit is already in progress.
        using var deadline = new CancellationTokenSource(SettingsTimeout);
        using var expiry = deadline.Token.Register(Expire);
        try
        {
            await Task.Run(() =>
            {
                if (completion.Task.IsCompleted) return;
                Directory.CreateDirectory(directory);
                using var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                created = true;
                JsonSerializer.Serialize(output, file, FileFormat);
                FlushSettings(output);
            }).ConfigureAwait(false);
            if (!completion.Task.IsCompleted) DispatchSettings(Commit);
        }
        catch (Exception ex)
        {
            if (Interlocked.Exchange(ref claimed, 1) == 0)
            {
                Finish(GameModeResult.Fail("玩法设置未保存，请检查配置和数据目录或稍后重试。"));
                LogSettingsError($"保存 {file.Mode} 设置失败：{ex.Message}");
            }
        }
        await completion.Task.ConfigureAwait(false);
        if (created)
        {
            try { File.Delete(temporary); }
            catch (Exception ex) { LogSettingsError($"临时设置文件清理失败：{ex.Message}"); }
        }
    }
}
