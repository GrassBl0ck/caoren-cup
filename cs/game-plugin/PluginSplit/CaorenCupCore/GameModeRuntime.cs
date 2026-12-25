using CaorenCup.Contracts;
using CaorenCup.Features;

namespace CaorenCup.Core;

/// <summary>
/// 统一管理模式选择、CVar 托管、Warmup 和 Live 生命周期。
/// 具体玩法由已注册的 Gamemode provider 提供。
/// </summary>
public sealed partial class GameModeRuntime : ICaorenCupGameModeRuntime, IDisposable
{
    private const int DefaultWarmupSeconds = GameModeDefaults.WarmupSeconds;
    private const int RoundRestoreTimeoutSeconds = 12;
    private const string AuthorityConflict = "其他模式正在控制比赛，请先结束该模式。";
    private const string CleanupRequired = "当前模式尚未恢复服务器设置，请先重试停止。";
    private readonly ManagedCvarScope _managedCvars;
    private readonly Action<float, Action> _scheduleTimer;
    private readonly Action<string> _executeServerCommand;
    private readonly Func<string?> _getCurrentMap;
    private readonly Action<string> _notify;
    private readonly Action? _resetFeatures;
    private readonly WaitingModeSession _waiting;
    private readonly Dictionary<string, string> _overrides = new(StringComparer.OrdinalIgnoreCase);
    private ActiveGameModeState _state = new(null, GameModeLifecycleState.Lobby, DefaultWarmupSeconds, 0);
    private ICaorenCupGameModeProvider? _activeProvider;
    private bool _providerNeedsStop;
    private bool _resumePreparationAfterCleanup;
    private string? _cvarOwner;
    private string? _roundBackupPrefix;
    private string? _roundBackupMap;
    private bool _preparingWarmup;
    private string? _warmupMap;
    private readonly Dictionary<string, (string Value, string Fallback)> _warmupSettings = new(StringComparer.OrdinalIgnoreCase);
    private ChaosWarmupBaseline? _baseline;
    internal Func<ChaosWarmupBaseline?> LoadChaosBaseline { get; set; } = ChaosWarmupBaseline.Load;
    internal ModeCvarLayers Layers { get; }
    internal Action<Action> AfterHostedMatch { get; init; } = action => action();
    internal Action<string>? AnnounceSettings { get; init; }
    internal Action<Action>? AfterNativePreset { get; init; }
    internal Action<string> LogWarmup { get; set; } = _ => { };
    internal Func<string, string?>? ReadWarmupCvar { get; init; }

    private sealed record PendingRoundRestore(int Round);
    private PendingRoundRestore? _pendingRoundRestore;

    public GameModeRuntime(
        ManagedCvarScope managedCvars,
        Action<float, Action> scheduleTimer,
        Action<string> executeServerCommand,
        Func<string?> getCurrentMap,
        Action<string> notify,
        Action? resetFeatures = null)
    {
        _managedCvars = managedCvars;
        _scheduleTimer = scheduleTimer;
        _executeServerCommand = executeServerCommand;
        _getCurrentMap = getCurrentMap;
        _notify = notify;
        _resetFeatures = resetFeatures;
        Layers = new(executeServerCommand);
        _waiting = new(managedCvars, new()
        {
            ExecuteServerCommand = executeServerCommand,
            GetCurrentMap = getCurrentMap,
            Notify = notify
        }, Layers);
    }

    public ActiveGameModeState State => _state;
    public GameModeDescriptor? RunningWaitingMode => _waiting.Running;
    public GameModeResult SuspendWaitingForHostedMatch() => _waiting.Stop();

    public bool ApplyHostedPreset(string modeId) => ApplyHostedPreset(modeId, new Dictionary<string, string>());

    public bool ApplyHostedPreset(string modeId, IReadOnlyDictionary<string, string> overrides)
    {
        if (!CaorenCupMatchAuthority.IsOwnedByAnother(this) || RunningWaitingMode is not null ||
            modeId is not ("competitive" or "ability" or "practice")) return false;
        if (overrides.Count > 0)
        {
            var descriptor = CaorenCupGameModeRegistry.Find(modeId)?.Descriptor;
            if (descriptor is null || overrides.Keys.Any(key => key is not ("mp_freezetime" or "mp_roundtime_defuse"
                or "mp_round_restart_delay" or "mp_startmoney" or "mp_buytime" or "mp_buy_anywhere")))
                throw new InvalidDataException("正式比赛不支持这组参数。");
            var validation = GameModeCvarValidator.Validate(descriptor, overrides, webSource: true);
            if (!validation.Success) throw new InvalidDataException(validation.Message);
        }
        Layers.Begin($"default_{modeId}.cfg");
        foreach (var (name, value) in overrides)
        {
            Layers.Track(name, value);
            _executeServerCommand($"{name} {value}");
        }
        return true;
    }

    public void ResumeWaitingAfterHostedMatch(string? previousWaitingMode)
    {
        if (OwnsMatch || RunningWaitingMode is not null) return;
        Layers.End();
        AfterHostedMatch(() =>
        {
            if (CaorenCupMatchAuthority.IsOwned || RunningWaitingMode is not null) return;
            if (CaorenCupGameModeRegistry.Find("warmup") is not ICaorenCupWaitingModeProvider) return;
            var fallback = ActivateWaitingMode(previousWaitingMode ?? "warmup", clearSelection: true);
            if (!fallback.Success && previousWaitingMode is not (null or "warmup"))
                fallback = ActivateWaitingMode("warmup", clearSelection: true);
            if (!fallback.Success) _notify($"回到等人模式失败：{fallback.Message}");
        });
    }
    internal string? MatchId => _state.MatchId;
    internal long RoundTimeline => _state.RoundTimeline;
    internal bool RoundRestorePending => _pendingRoundRestore is not null;

    public bool IsLocalMatchActive => OwnsMatch && _activeProvider is ICaorenCupLocalGameModeProvider;
    private bool OwnsMatch => CaorenCupMatchAuthority.IsOwnedBy(this);
    internal bool SuppressAutomaticBots => !OwnsMatch && !CaorenCupMatchAuthority.IsOwnedByAnother(this);
    internal bool CleanupPending => _state.Lifecycle == GameModeLifecycleState.Error && OwnsMatch;

    internal string? GetRoundBackupFileName(int round)
    {
        if (_state.Lifecycle != GameModeLifecycleState.Live || round < 1 || _roundBackupPrefix is null
            || !string.Equals(_roundBackupMap, _getCurrentMap(), StringComparison.OrdinalIgnoreCase))
            return null;

        // The engine's round00 file holds the start of the first played round.
        return $"{_roundBackupPrefix}_round{round - 1:D2}.txt";
    }

    internal GameModeResult RequestRoundRestore(int round)
    {
        if (RoundRestorePending)
            return GameModeResult.Fail("正在等待 CS2 载入上一条回合恢复请求。");
        var fileName = GetRoundBackupFileName(round);
        if (fileName is null || !OwnsMatch)
            return GameModeResult.Fail("当前没有可恢复回合的正式对局。");

        var pending = new PendingRoundRestore(round);
        _pendingRoundRestore = pending;
        try
        {
            _scheduleTimer(RoundRestoreTimeoutSeconds, () =>
            {
                if (!ReferenceEquals(_pendingRoundRestore, pending)) return;
                _pendingRoundRestore = null;
                _notify($"等待 CS2 载入第 {round} 回合超时。管理员可以重试。");
            });
            _executeServerCommand($"mp_backup_restore_load_file {fileName}");
        }
        catch (Exception ex)
        {
            _pendingRoundRestore = null;
            return GameModeResult.Fail($"提交回合恢复失败：{ex.Message}");
        }

        var message = $"管理员已请求恢复至第 {round} 回合开局，等待 CS2 载入备份。";
        _notify(message);
        return GameModeResult.Ok(message);
    }

    internal bool ConfirmRoundRestore(int round)
    {
        if (_pendingRoundRestore?.Round != round || _state.Lifecycle != GameModeLifecycleState.Live || !OwnsMatch)
            return false;

        _pendingRoundRestore = null;
        _state = _state with { RoundTimeline = _state.RoundTimeline + 1 };
        _notify($"CS2 已恢复第 {round} 回合。");
        return true;
    }

    public IReadOnlyList<GameModeDescriptor> AvailableModes =>
        CaorenCupGameModeRegistry.Snapshot()
            .Select(provider => provider.Descriptor)
            .OrderBy(descriptor => descriptor.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    public GameModeResult SelectMode(string modeId) => SelectMode(modeId, allowRecovery: false);

    public GameModeResult SelectForRecovery(string modeId) => SelectMode(modeId, allowRecovery: true);

    private GameModeResult SelectMode(string modeId, bool allowRecovery)
    {
        if (_disposed) return GameModeResult.Fail("模式管理已卸载。");
        if (_settingsWrite is not null) return SettingsBusy();
        if (CaorenCupMatchAuthority.IsOwnedByAnother(this)) return GameModeResult.Fail(AuthorityConflict);
        if (CleanupPending) return GameModeResult.Fail(CleanupRequired);
        var normalized = PluginHelpCatalog.ResolveMode(modeId);
        if (string.IsNullOrWhiteSpace(normalized))
            return GameModeResult.Fail("模式 ID 不能为空。");
        if (CaorenCupPracticeState.IsPracticeActive)
            return GameModeResult.Fail("请先使用 /exitprac 退出练习模式。");
        if (_state.Lifecycle is GameModeLifecycleState.Warmup or GameModeLifecycleState.Live or GameModeLifecycleState.Stopping)
            return GameModeResult.Fail("Warmup 或正式比赛开始后不能切换模式。");

        var provider = CaorenCupGameModeRegistry.Find(normalized);
        if (provider is null)
            return GameModeResult.Fail($"模式未加载或不存在：{normalized}");
        if (!provider.Descriptor.Available)
            return GameModeResult.Fail($"模式当前不可用：{normalized}");

        if (provider is ICaorenCupWaitingModeProvider waiting)
            return SwitchWaitingMode(waiting, clearSelection: true);

        if (ReferenceEquals(_activeProvider, provider) && _state.Lifecycle == GameModeLifecycleState.Lobby &&
            _state.CvarOverrides is not null)
            return GameModeResult.Ok($"已选择{provider.Descriptor.DisplayName}，保留本次开赛参数。");

        IReadOnlyDictionary<string, string>? panel = null;
        string? recovery = null;
        if (Shared(provider))
        {
            var settings = SettingsFor(provider);
            if (settings is null)
            {
                var fault = _settingsErrors[normalized];
                if (!allowRecovery || !fault.Recoverable) return GameModeResult.Fail(fault.Message);
                recovery = fault.Message;
            }
            else panel = settings.Panel;
        }
        if (_activeProvider is not null && !string.Equals(_activeProvider.Descriptor.Id, normalized, StringComparison.OrdinalIgnoreCase))
            _managedCvars.ResetOwner(_cvarOwner ?? string.Empty, _executeServerCommand);

        _activeProvider = provider;
        _cvarOwner = $"gamemode:{provider.Descriptor.Id}";
        _overrides.Clear();
        if (panel is not null)
            foreach (var (name, value) in panel) _overrides[name] = value;
        _state = _state with
        {
            ModeId = provider.Descriptor.Id,
            CvarOverrides = recovery is null ? panel ?? new Dictionary<string, string>() : null,
            MatchId = null,
            RoundTimeline = 0,
            Lifecycle = GameModeLifecycleState.Lobby,
            WarmupSeconds = provider.Descriptor.DefaultWarmupSeconds,
            Error = recovery,
            Revision = _state.Revision + 1,
        };
        if (recovery is not null) return GameModeResult.Ok(recovery);
        var message = normalized == "duel"
            ? "已选择单挑。换图、改回合后无需重选，双方选好 T/CT 后用 /duel start 开始。"
            : $"已选择模式：{provider.Descriptor.DisplayName}，尚未启动。准备好后用 /{normalized} start 或 /gm start 开始。";
        _notify(message);
        return GameModeResult.Ok(message);
    }

    public GameModeResult SetOverride(string name, string value, bool webSource) =>
        SetOverrides(_state.ModeId, new Dictionary<string, string> { [name?.Trim() ?? string.Empty] = value }, webSource);

    public GameModeResult SetPreparation(IReadOnlyDictionary<string, string> overrides, int? warmupSeconds) =>
        SetOverrides(_state.ModeId, overrides, webSource: true, warmupSeconds);

    internal GameModeResult SetOverrides(string? modeId, IReadOnlyDictionary<string, string> options, bool webSource,
        int? warmupSeconds = null, bool reset = false)
    {
        if (_disposed) return GameModeResult.Fail("模式管理已卸载。");
        if (_settingsWrite is not null) return SettingsBusy();
        if (warmupSeconds is < 1 or > 300) return GameModeResult.Fail("热身秒数必须在 1 至 300 之间。");
        if (CaorenCupMatchAuthority.IsOwnedByAnother(this)) return GameModeResult.Fail(AuthorityConflict);
        if (CleanupPending) return GameModeResult.Fail(CleanupRequired);
        if (_activeProvider is null || string.IsNullOrWhiteSpace(_state.ModeId))
            return GameModeResult.Fail("请先选择模式。");
        if (!string.Equals(_state.ModeId, modeId, StringComparison.OrdinalIgnoreCase))
            return GameModeResult.Fail($"请先用 /gm {modeId} 选择该模式。");
        if (_state.Lifecycle is GameModeLifecycleState.Warmup or GameModeLifecycleState.Live or GameModeLifecycleState.Stopping)
            return GameModeResult.Fail("Warmup 或正式比赛开始后不能修改模式 CVar。");

        if (Shared(_activeProvider) && (_state.Lifecycle != GameModeLifecycleState.Lobby ||
            !ReferenceEquals(CaorenCupGameModeRegistry.Find(_state.ModeId), _activeProvider)))
            return GameModeResult.Fail("请在赛前重新选择已加载的模式。");
        if (options.Any(item => string.IsNullOrEmpty(item.Value))) return GameModeResult.Fail("模式参数不能为空。");
        var validation = GameModeCvarValidator.Validate(
            _activeProvider.Descriptor, options, webSource);
        if (!validation.Success) return validation;

        if (Shared(_activeProvider))
            return UpdateSettings(_activeProvider, options, reset, warmupSeconds);
        if (_activeProvider is IEntertainmentOptions settings)
        {
            var combined = new Dictionary<string, string>(_overrides, StringComparer.OrdinalIgnoreCase);
            foreach (var (name, value) in options) combined[name] = value;
            var checkedSettings = settings.ValidateOverrides(combined);
            if (!checkedSettings.Success) return checkedSettings;
        }
        return ApplyOverrides(options, options, warmupSeconds, reset);
    }

    private GameModeResult ApplyOverrides(IReadOnlyDictionary<string, string> options,
        IReadOnlyDictionary<string, string> announced, int? warmupSeconds, bool reset)
    {
        var provider = _activeProvider!;
        foreach (var (name, value) in options) _overrides[name] = value;
        if (warmupSeconds is null && options.TryGetValue("mp_warmuptime", out var duration)
            && int.TryParse(duration, out var seconds)) warmupSeconds = seconds;
        // Store duration only once, including modes that have no editable mp_warmuptime.
        _overrides.Remove("mp_warmuptime");
        _state = _state with
        {
            WarmupSeconds = warmupSeconds ?? _state.WarmupSeconds,
            Error = reset ? null : _state.Error,
            CvarOverrides = new Dictionary<string, string>(_overrides, StringComparer.OrdinalIgnoreCase),
            Revision = _state.Revision + 1
        };
        var changes = announced.Where(item => !item.Key.Equals("mp_warmuptime", StringComparison.OrdinalIgnoreCase))
            .Select(option => EntertainmentNotice.Setting(option.Key, option.Value)).ToList();
        if (reset) changes.Insert(0, "恢复服主配置");
        if (warmupSeconds.HasValue) changes.Add($"热身 {warmupSeconds} 秒");
        if (changes.Count == 0) return GameModeResult.Ok("已保留本次参数。");
        var values = string.Join("、", changes);
        var timing = Shared(provider) && (reset || announced.Keys.Any(key => key.StartsWith("css_", StringComparison.Ordinal)))
            ? "从下次开赛起跨局保留" : "将在模式启动时应用";
        var message = $"模式 {provider.Descriptor.DisplayName} 参数 {values}，{timing}。";
        if (provider is IEntertainmentOptions && AnnounceSettings != null)
            AnnounceSettings(message);
        else
            _notify(message);
        return GameModeResult.Ok(message);
    }

    public GameModeResult Start(string? mapName = null, int? warmupSeconds = null)
    {
        if (_disposed) return GameModeResult.Fail("模式管理已卸载。");
        if (_settingsWrite is not null) return SettingsBusy();
        if (CaorenCupMatchAuthority.IsOwnedByAnother(this)) return GameModeResult.Fail(AuthorityConflict);
        if (CleanupPending) return GameModeResult.Fail(CleanupRequired);
        if (_activeProvider is null)
            return GameModeResult.Fail("请先选择模式。");
        if (Shared(_activeProvider) && _state.CvarOverrides is null)
            return GameModeResult.Fail("玩法设置不可用，请先恢复服主配置。");
        if (CaorenCupPracticeState.IsPracticeActive)
            return GameModeResult.Fail("请先使用 /exitprac 退出练习模式。");
        if (_state.Lifecycle is GameModeLifecycleState.Warmup or GameModeLifecycleState.Live or GameModeLifecycleState.Stopping)
            return GameModeResult.Fail("当前已有模式正在运行。");

        if (!ReferenceEquals(CaorenCupGameModeRegistry.Find(_activeProvider.Descriptor.Id), _activeProvider))
            return GameModeResult.Fail("已选模式已卸载，请重新选择。");

        var provider = _activeProvider;
        var seconds = warmupSeconds ?? _state.WarmupSeconds;
        if (seconds is < 1 or > 300)
            return GameModeResult.Fail("Warmup 秒数必须在 1 到 300 之间。");

        bool paced = UsesPacedWarmup(provider.Descriptor.Id);
        GameModeStartRequest request;
        try
        {
            request = new GameModeStartRequest(provider.Descriptor.Id, mapName ?? _getCurrentMap(), seconds,
                new Dictionary<string, string>(_overrides, StringComparer.OrdinalIgnoreCase));
            // Check readiness before interrupting the waiting activity. Paced modes validate
            // outside the chat/menu callback, after installing their native warmup gate.
            if (!paced)
            {
                var ready = provider.ValidateStart(request, CreateContext(seconds));
                if (!ready.Success) return GameModeResult.Fail($"{ready.Message} {RetryHint(provider.Descriptor.Id)}");
            }
        }
        catch (Exception ex) { return GameModeResult.Fail($"无法读取开赛条件：{ex.Message}"); }

        if (!CaorenCupMatchAuthority.TryAcquireCore(this))
            return GameModeResult.Fail(AuthorityConflict);

        bool waitingRestoreQueued = RunningWaitingMode is not null;
        if (waitingRestoreQueued)
        {
            var stopped = _waiting.Stop();
            if (!stopped.Success || stopped.Pending)
            {
                CaorenCupMatchAuthority.Release(this);
                return stopped;
            }
        }

        _warmupMap = provider.Descriptor.RequiredMap ?? request.MapName;
        _warmupStartedAt = Environment.TickCount64;
        _preparingWarmup = true;
        _state = _state with
        {
            MatchId = Guid.NewGuid().ToString("N"), RoundTimeline = 0,
            Lifecycle = GameModeLifecycleState.Warmup, WarmupSeconds = seconds,
            Error = null, Revision = _state.Revision + 1
        };
        var revision = _state.Revision;
        if (paced)
        {
            try
            {
                SchedulePacedWarmup(provider, request);
                _scheduleTimer(seconds, () => OnWarmupExpired(revision));
            }
            catch (Exception ex) { return FailAndRestore($"准备热身失败：{ex.Message}"); }
            _notify($"已启动 {provider.Descriptor.DisplayName}，热身 {seconds} 秒，正在准备。");
            return GameModeResult.Ok($"正在准备{provider.Descriptor.DisplayName}热身。");
        }
        try
        {
            bool warmupPresetQueued = ApplyWarmupPreset(provider, baselineApplied: false);
            // Waiting-mode CVar restoration uses the engine command queue. Local providers
            // take snapshots and write immediately, so they need the same barrier as native presets.
            if ((waitingRestoreQueued || warmupPresetQueued) && AfterNativePreset is { } afterPreset)
            {
                var mapBeforePreset = _getCurrentMap();
                afterPreset(() => CompleteQueuedWarmup(provider, seconds, revision, mapBeforePreset));
                _scheduleTimer(seconds, () => OnWarmupExpired(revision));
                _notify($"已启动 {provider.Descriptor.DisplayName}，热身 {seconds} 秒，正在准备。");
                return GameModeResult.Ok($"正在准备{provider.Descriptor.DisplayName}热身。");
            }

            var started = PrepareWarmup(provider, seconds);
            if (!started.Success) return FailAndRestore(started.Message);
            _notify($"已启动 {provider.Descriptor.DisplayName}，热身 {seconds} 秒。");
            _scheduleTimer(seconds, () => OnWarmupExpired(revision));
            return started;
        }
        catch (Exception ex) { return FailAndRestore($"启动模式失败：{ex.Message}"); }
    }

    private static bool UsesPacedWarmup(string? modeId) => modeId is "chaos" or "random";

    private void CompleteQueuedWarmup(ICaorenCupGameModeProvider provider, int seconds, long revision, string? originalMap)
    {
        if (!_preparingWarmup || _state.Revision != revision || !OwnsMatch) return;
        GameModeResult result;
        try
        {
            result = originalMap == _getCurrentMap()
                && ReferenceEquals(CaorenCupGameModeRegistry.Find(provider.Descriptor.Id), provider)
                    ? PrepareWarmup(provider, seconds)
                    : GameModeResult.Fail("地图或已加载的模式已变更。");
        }
        catch (Exception ex) { result = GameModeResult.Fail(ex.Message); }
        if (!result.Success)
        {
            var failure = FailAndRestore($"准备热身失败：{result.Message}");
            _notify(failure.Message);
        }
    }

    // Timer callbacks run outside player chat / menu dispatch. Don't queue the next set until
    // the previous tick has finished; a hitch must not cause all remaining writes in one tick.
    private void SchedulePacedWarmup(ICaorenCupGameModeProvider provider, GameModeStartRequest request)
    {
        long revision = _state.Revision;
        string? map = _getCurrentMap();
        void Later(Action step) => _scheduleTimer(.1f, () =>
        {
            if (!_preparingWarmup || _state.Revision != revision || !OwnsMatch) return;
            try
            {
                if (map != _getCurrentMap() || !ReferenceEquals(CaorenCupGameModeRegistry.Find(request.ModeId), provider))
                    throw new InvalidOperationException("地图或已加载的模式已变更。");
                step();
            }
            catch (Exception ex)
            {
                var failure = FailAndRestore($"准备热身失败：{ex.Message}");
                _notify(failure.Message);
            }
        });

        void Begin()
        {
            var result = PrepareWarmup(provider, request.WarmupSeconds);
            if (!result.Success) throw new InvalidOperationException(result.Message);
            _baseline = null;
        }
        void QueuePreset(bool baselineApplied)
        {
            // The engine can append an exec's expanded commands behind writes made in
            // this callback. Give it a separate frame before applying the actual mode rules.
            if (ApplyWarmupPreset(provider, baselineApplied)) Later(Begin);
            else Begin();
        }
        void ApplyBatch()
        {
            if (!_baseline!.Advance()) { Later(ApplyBatch); return; }
            LogWarmup($"{provider.Descriptor.DisplayName} common baseline applied; changed={_baseline.Changed}");
            Later(() => QueuePreset(true));
        }
        Later(() =>
        {
            RememberWarmupGate(request.WarmupSeconds);
            ReapplyWarmupSettings(provider.Descriptor.Id);
            _executeServerCommand("mp_warmup_start");
            var result = provider.ValidateStart(request, CreateContext(request.WarmupSeconds));
            if (!result.Success) throw new InvalidOperationException(result.Message);
            _baseline = LoadChaosBaseline();
            if (_baseline is not null) { ApplyBatch(); return; }

            // A custom config may contain aliases, nested execs, quoted strings, etc.
            // Preserve it as a single engine exec rather than parsing or rewriting it.
            LogWarmup($"{provider.Descriptor.DisplayName} common baseline: native exec for custom/missing config");
            QueuePreset(false);
        });
    }

    internal void InterruptWarmupOnMapEnd()
    {
        if (!OwnsMatch || _state.Lifecycle != GameModeLifecycleState.Warmup) return;
        // RUSH changes to its required map as part of startup. Local modes own their map
        // cleanup and signal completion through the original context's RequestStop.
        if (_activeProvider is ICaorenCupLocalGameModeProvider || _activeProvider?.Descriptor.RequiredMap is not null) return;
        StopFromProvider();
    }

    private bool ApplyWarmupPreset(ICaorenCupGameModeProvider provider, bool baselineApplied)
    {
        Layers.Begin(provider.Descriptor.ConfigFileName, baselineApplied);
        return !baselineApplied || provider.Descriptor.ConfigFileName is not null;
    }

    private GameModeResult PrepareWarmup(ICaorenCupGameModeProvider provider, int seconds)
    {
        var context = CreateContext(seconds);
        _providerNeedsStop = true;
        var warmup = provider.OnWarmupStarted(context);
        if (!warmup.Success) return warmup;

        if (provider is not ICaorenCupLocalGameModeProvider)
        {
            _warmupSettings.Clear();
            foreach (var definition in provider.Descriptor.Cvars)
            {
                // Plugin-only settings travel in GameModeStartRequest, never through the command queue.
                if (definition.Name.StartsWith("css_", StringComparison.OrdinalIgnoreCase)) continue;
                var value = _overrides.TryGetValue(definition.Name, out var overrideValue)
                    ? overrideValue
                    : Layers.DefaultFor(definition);
                _warmupSettings[definition.Name] = (value, definition.DefaultValue);
            }
            _roundBackupPrefix = $"caoren_backup_{MatchId}";
            _roundBackupMap = _warmupMap;
            _warmupSettings["mp_backup_round_auto"] = ("1", "1");
            _warmupSettings["mp_backup_round_file"] = (_roundBackupPrefix, "backup");
            _warmupSettings["mp_backup_round_file_pattern"] = ("%prefix%_round%round%.txt", "%prefix%_round%round%.txt");
            RememberWarmupGate(seconds);
            ReapplyWarmupSettings(provider.Descriptor.Id);
            if (!UsesPacedWarmup(provider.Descriptor.Id)) _executeServerCommand("mp_warmup_start");
        }
        _preparingWarmup = false;
        return GameModeResult.Ok("模式已进入热身。");
    }

    private void RememberWarmupGate(int seconds)
    {
        var duration = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _warmupSettings["mp_warmuptime"] = (duration, "20");
        _warmupSettings["mp_warmup_pausetimer"] = ("1", "0");
    }

    private void SetWarmupCvar(string name, string value, string fallback)
    {
        Layers.Track(name, value);
        _managedCvars.Set(_cvarOwner!, name, value, fallback, _executeServerCommand);
    }

    public void ReapplyWarmupSettings(string modeId)
    {
        if (_state.Lifecycle != GameModeLifecycleState.Warmup || _state.ModeId != modeId || !OwnsMatch) return;
        foreach (var (name, setting) in _warmupSettings)
            SetWarmupCvar(name, setting.Value, setting.Fallback);
    }

    public GameModeResult Stop()
    {
        if (_settingsWrite is not null) return SettingsBusy();
        if (CaorenCupMatchAuthority.IsOwnedByAnother(this)) return GameModeResult.Fail(AuthorityConflict);
        _resumePreparationAfterCleanup = false;
        if (CaorenCupGameModeRegistry.Find("warmup") is not ICaorenCupWaitingModeProvider { Descriptor.Available: true } warmup)
        {
            if (!OwnsMatch && _state.ModeId is not null)
            {
                ClearSelection();
                _notify("已取消开赛准备。");
                return GameModeResult.Ok("已取消开赛准备。");
            }
            return StopFormalMode();
        }
        if (OwnsMatch)
        {
            var stopped = StopFormalMode();
            if (!stopped.Success || stopped.Pending) return stopped;
        }
        return SwitchWaitingMode(warmup, clearSelection: true);
    }

    private GameModeResult StopFormalMode()
    {
        if (CaorenCupMatchAuthority.IsOwnedByAnother(this)) return GameModeResult.Fail(AuthorityConflict);
        if (_activeProvider is null)
        {
            _state = _state with { Lifecycle = GameModeLifecycleState.Stopped, Revision = _state.Revision + 1 };
            return GameModeResult.Ok("当前没有正在运行的模式。");
        }

        if (_activeProvider is ICaorenCupLocalGameModeProvider && !OwnsMatch)
            return GameModeResult.Ok("当前没有正在运行的模式。");
        if (!CaorenCupMatchAuthority.TryAcquireCore(this))
            return GameModeResult.Fail(AuthorityConflict);

        _pendingRoundRestore = null;
        var result = RestoreModeSettings(_preparingWarmup && !_providerNeedsStop ? null : _activeProvider);
        if (result.Pending)
        {
            if (_state.Lifecycle != GameModeLifecycleState.Stopping)
                _state = _state with { Lifecycle = GameModeLifecycleState.Stopping, Revision = _state.Revision + 1 };
            return result;
        }
        if (!result.Success) return SetError(result.Message);

        _state = _state with { Lifecycle = GameModeLifecycleState.Stopped, Error = null, Revision = _state.Revision + 1 };
        CaorenCupMatchAuthority.Release(this);
        _notify($"已停止 {_activeProvider.Descriptor.DisplayName}，模式 CVar 已恢复。");
        return result;
    }

    public string GetStatusText()
    {
        var selected = _activeProvider?.Descriptor.DisplayName;
        if (CaorenCupPracticeState.IsPracticeActive)
            return "当前模式：练习 | 状态：运行中";
        if (RunningWaitingMode is { } waiting)
        {
            return selected is null
                ? $"当前模式：{waiting.DisplayName} | 状态：运行中"
                : $"{selected}待开赛 | 等人中：{waiting.DisplayName} | /gm start 开始";
        }
        var error = string.IsNullOrWhiteSpace(_state.Error) ? string.Empty : $"，错误：{_state.Error}";
        var phase = _state.Lifecycle switch
        {
            GameModeLifecycleState.Lobby => selected is null ? "等待选择" : "待开赛",
            GameModeLifecycleState.Warmup => _preparingWarmup ? "准备热身" : $"热身中（{_state.WarmupSeconds} 秒）",
            GameModeLifecycleState.Live => "比赛中",
            GameModeLifecycleState.Stopping => "正在停止",
            GameModeLifecycleState.Stopped => "已停止",
            GameModeLifecycleState.Error => "运行异常",
            _ => "未知状态",
        };
        return $"当前模式：{selected ?? "未选择"} | 状态：{phase}{error}";
    }

    internal GameModeResult? FinishLiveMatch() =>
        OwnsMatch && _state.Lifecycle == GameModeLifecycleState.Live ? Stop() : null;

    public void Dispose()
    {
        _disposed = true;
        _settingsWrite?.TrySetResult(GameModeResult.Fail("插件正在卸载，请重新核对设置。"));
        _settingsWrite = null;
        _waiting.Stop();
        if (!OwnsMatch) return;
        try
        {
            var result = StopFormalMode();
            if (!result.Success) Console.Error.WriteLine($"[草人杯] {result.Message}");
        }
        finally { CaorenCupMatchAuthority.Release(this); }
    }

    internal void StartDefaultWaitingMode()
    {
        if (OwnsMatch || CaorenCupMatchAuthority.IsOwnedByAnother(this) || RunningWaitingMode is not null) return;
        var result = ActivateWaitingMode("deathmatch", clearSelection: false);
        if (!result.Success) result = ActivateWaitingMode("warmup", clearSelection: false);
        if (!result.Success) _notify(result.Message);
    }

    internal void OnMapEnd()
    {
        _changingMap = true;
        // A required-map launch (RUSH) may change level before its own writes have drained.
        if (OwnsMatch && _state.Lifecycle == GameModeLifecycleState.Warmup && _warmupMap != _getCurrentMap()) return;
        Layers.CaptureMapEnd();
        InterruptWarmupOnMapEnd();
    }

    internal void OnMapStart()
    {
        _changingMap = false;
        if (!OwnsMatch)
        {
            ReapplyWaitingModeAfterMapChange();
            return;
        }
        if (_preparingWarmup || _activeProvider is null ||
            _state.Lifecycle is not (GameModeLifecycleState.Warmup or GameModeLifecycleState.Live)) return;
        try
        {
            Layers.Reapply();
            foreach (var (name, setting) in _warmupSettings)
            {
                if (_state.Lifecycle == GameModeLifecycleState.Live &&
                    name is "mp_warmuptime" or "mp_warmup_pausetimer") continue;
                SetWarmupCvar(name, setting.Value, setting.Fallback);
            }
            Layers.FinishMapChange();
        }
        catch (Exception ex) { _notify($"换图后恢复模式配置失败：{ex.Message}"); }
    }

    internal void ReapplyWaitingModeAfterMapChange()
    {
        if (OwnsMatch || CaorenCupMatchAuthority.IsOwnedByAnother(this) ||
            RunningWaitingMode is null || RepairWaitingModeRegistration()) return;
        var result = _waiting.Reapply();
        if (!result.Success) _notify($"等人模式恢复失败：{result.Message}");
    }

    internal bool RepairWaitingModeRegistration()
    {
        if (OwnsMatch || CaorenCupMatchAuthority.IsOwnedByAnother(this)) return false;
        var detached = _waiting.DetachStaleProvider(out var previousMode);
        if (!detached.Success)
        {
            _notify(detached.Message);
            return true;
        }

        if (previousMode is null)
        {
            if (RunningWaitingMode is not null ||
                (CaorenCupGameModeRegistry.Find("deathmatch") is not ICaorenCupWaitingModeProvider { Descriptor.Available: true } &&
                 CaorenCupGameModeRegistry.Find("warmup") is not ICaorenCupWaitingModeProvider { Descriptor.Available: true }))
                return false;
            StartDefaultWaitingMode();
            return true;
        }

        var result = ActivateWaitingMode(previousMode, clearSelection: false);
        if (!result.Success && RunningWaitingMode is null)
            result = ActivateWaitingMode(previousMode == "warmup" ? "deathmatch" : "warmup", clearSelection: false);
        if (!result.Success) _notify($"等人模式恢复失败：{result.Message}");
        return true;
    }

    private GameModeResult ActivateWaitingMode(string modeId, bool clearSelection)
    {
        var provider = CaorenCupGameModeRegistry.Find(modeId);
        return provider is ICaorenCupWaitingModeProvider { Descriptor.Available: true } waiting
            ? SwitchWaitingMode(waiting, clearSelection)
            : GameModeResult.Fail($"等人模式未加载：{modeId}");
    }

    private void ClearSelection()
    {
        _activeProvider = null;
        _cvarOwner = null;
        _overrides.Clear();
        _state = new(null, GameModeLifecycleState.Lobby, DefaultWarmupSeconds, _state.Revision + 1);
    }

    private GameModeResult SwitchWaitingMode(ICaorenCupWaitingModeProvider waiting, bool clearSelection)
    {
        var previousId = RunningWaitingMode?.Id;
        var result = _waiting.SwitchTo(waiting);
        if (!result.Success || result.Pending) return result;
        var changed = previousId != RunningWaitingMode?.Id;
        if (clearSelection && _activeProvider is not null)
        {
            var cancelled = _state.Lifecycle is GameModeLifecycleState.Lobby or GameModeLifecycleState.Error;
            ClearSelection();
            if (cancelled && !changed) _notify("已取消开赛准备。");
        }
        else if (changed) _state = _state with { Revision = _state.Revision + 1 };
        if (changed) _notify($"已进入{waiting.Descriptor.DisplayName}。");
        return result;
    }

    private void OnWarmupExpired(long revision)
    {
        if (!OwnsMatch || _state.Revision != revision
            || _state.Lifecycle != GameModeLifecycleState.Warmup || _activeProvider is null) return;

        GameModeResult result;
        try
        {
            result = VerifyWarmup(_activeProvider);
            if (result.Success) result = EnterLive(_activeProvider);
        }
        catch (Exception ex) { result = GameModeResult.Fail(ex.Message); }
        if (!result.Success)
        {
            var failure = FailAndRestore(result.Message);
            _notify($"模式进入正式比赛失败：{failure.Message}");
        }
    }

    private GameModeResult VerifyWarmup(ICaorenCupGameModeProvider provider)
    {
        if (_preparingWarmup) return GameModeResult.Fail("热身结束时，模式准备尚未完成。");
        if (!ReferenceEquals(CaorenCupGameModeRegistry.Find(provider.Descriptor.Id), provider))
            return GameModeResult.Fail("热身期间模式已卸载或重新加载。");
        if (_warmupMap is { Length: > 0 } && !string.Equals(_warmupMap, _getCurrentMap(), StringComparison.OrdinalIgnoreCase))
            return GameModeResult.Fail($"当前地图与开赛要求不一致（需要 {_warmupMap}）。");
        if (ReadWarmupCvar is { } read)
        {
            foreach (var (name, setting) in _warmupSettings)
            {
                // css_ 参数由玩法插件直接读取并校验，不是 CS2 原生 CVar。
                if (name.StartsWith("css_", StringComparison.OrdinalIgnoreCase)) continue;
                var current = read(name);
                if (!GameModeCvarValidator.MatchesAppliedValue(current, setting.Value))
                    return GameModeResult.Fail($"热身参数 {name} 未生效（应为 {setting.Value}，读到 {current ?? "不可读取"}）。");
            }
        }
        return provider.VerifyWarmup(CreateContext(_state.WarmupSeconds));
    }

    private GameModeResult EnterLive(ICaorenCupGameModeProvider provider)
    {
        var result = provider.OnLiveStarted(CreateContext());
        if (!result.Success) return result;

        _state = _state with
        {
            Lifecycle = GameModeLifecycleState.Live,
            Error = null,
            Revision = _state.Revision + 1,
        };
        _notify($"{provider.Descriptor.DisplayName} Warmup 结束，已进入正式比赛。");
        return result;
    }

    private static string RetryHint(string modeId) => $"已保留模式和设置，准备好后用 /{modeId} start 或 /gm start 重试。";

    private GameModeResult FailAndRestore(string message) => FailAndRestore(message, out _);

    private GameModeResult FailAndRestore(string message, out GameModeResult cleanup)
    {
        var keepSelection = _activeProvider is { Descriptor.Available: true } &&
            ReferenceEquals(_activeProvider, CaorenCupGameModeRegistry.Find(_state.ModeId));
        var heldNativeWarmup = _warmupSettings.ContainsKey("mp_warmup_pausetimer");
        cleanup = RestoreModeSettings(_providerNeedsStop ? _activeProvider : null);
        if (!cleanup.Success || cleanup.Pending)
        {
            _resumePreparationAfterCleanup = keepSelection;
            if (heldNativeWarmup) _executeServerCommand("mp_warmup_pausetimer 1");
            return SetError($"{message} {cleanup.Message}");
        }

        _resumePreparationAfterCleanup = false;
        // Expire the old match and all its callbacks, but retain the selected provider and its options.
        _state = _state with { MatchId = null, RoundTimeline = 0 };
        var result = SetError(keepSelection ? $"{message} {RetryHint(_state.ModeId!)}" : message);
        CaorenCupMatchAuthority.Release(this);
        if (CaorenCupGameModeRegistry.Find("warmup") is ICaorenCupWaitingModeProvider { Descriptor.Available: true } warmup)
        {
            var fallback = SwitchWaitingMode(warmup, clearSelection: !keepSelection);
            if (fallback.Success)
            {
                if (keepSelection) _state = _state with { Lifecycle = GameModeLifecycleState.Lobby, Error = null };
                return result;
            }
            _notify($"回到无限热身失败：{fallback.Message}");
        }
        if (heldNativeWarmup) _executeServerCommand("mp_warmup_pausetimer 1");
        return result;
    }

    private GameModeResult RestoreModeSettings(ICaorenCupGameModeProvider? provider)
    {
        try
        {
            _preparingWarmup = false;
            _baseline?.Rollback();
            _baseline = null;
            var result = provider?.OnStopped(CreateContext()) ?? GameModeResult.Ok("模式设置已恢复。");
            if (result.Success && !result.Pending) _providerNeedsStop = false;
            _managedCvars.ResetOwner(_cvarOwner ?? string.Empty, _executeServerCommand);
            Layers.End();
            _warmupSettings.Clear();
            _warmupMap = null;
            return result;
        }
        catch (Exception ex)
        {
            return GameModeResult.Fail($"模式设置恢复失败，请重试停止：{ex.Message}");
        }
    }

    private GameModeResult SetError(string message)
    {
        _state = _state with
        {
            Lifecycle = GameModeLifecycleState.Error,
            Error = message,
            Revision = _state.Revision + 1,
        };
        return GameModeResult.Fail(message);
    }

    private GameModeResult StopFromProvider()
    {
        if (_state.Lifecycle != GameModeLifecycleState.Warmup && !_resumePreparationAfterCleanup)
            return Stop();

        // A provider can finish cleanup on the next map. Acknowledge the cleanup, not the failed start.
        var result = FailAndRestore("热身已中断。", out var cleanup);
        _notify(result.Message);
        return cleanup;
    }

    private GameModeRuntimeContext CreateContext(int warmupSeconds = 0)
    {
        var provider = _activeProvider;
        var matchId = _state.MatchId;
        return new()
        {
            WarmupSeconds = warmupSeconds,
            ModePreset = Layers.ModePreset,
            RequestStop = () => OwnsMatch && matchId is not null && _state.MatchId == matchId
                && ReferenceEquals(provider, _activeProvider)
                ? StopFromProvider() : GameModeResult.Fail("模式生命周期已经变化。"),
        ExecuteServerCommand = command =>
        {
            // 开赛重置必须先清理旧托管项，再建立本模式快照。
            // 排入控制台队列会在 Set 之后 ResetAll，并把旧值追加到新值后面。
            if (_resetFeatures is not null && command.Trim().Equals("css_reset_plu", StringComparison.OrdinalIgnoreCase))
                _resetFeatures();
            else
                _executeServerCommand(command);
        },
        GetCurrentMap = _getCurrentMap,
        Notify = _notify,
        };
    }
}
