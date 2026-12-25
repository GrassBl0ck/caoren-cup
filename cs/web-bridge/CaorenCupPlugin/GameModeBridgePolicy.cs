using CaorenCup.Contracts;
using CaorenCup.Contracts.MatchRuntime;

namespace CaorenCupPlugin;

public sealed record ServerActivityHeartbeat(string ModeId, string Phase);

public static class GameModeBridgePolicy
{
    private const string InfectionMode = "infection";

    // Server activity is independent of which modes have a tutorial.
    private static bool IsMatchMode(string? id) => id is
        "competitive" or "undercover" or "ability" or "rush" or "duel" or "unbalanced" or "chaos" or "random";

    public static bool IsAdvertised(GameModeDescriptor descriptor, string? currentMap) =>
        descriptor.Available && GameModeCommandPolicy.IsAllowedMode(descriptor.Id) &&
        (descriptor.Id != InfectionMode || (!string.IsNullOrWhiteSpace(currentMap) && descriptor.SupportsMap(currentMap)));

    public static object? ToHeartbeatState(ActiveGameModeState? state) => state is null || !GameModeCommandPolicy.IsAllowedMode(state.ModeId) ? null : new
    {
        state.ModeId, Lifecycle = state.Lifecycle.ToString(), state.WarmupSeconds, state.Revision, state.Error,
        CvarOverrides = state.CvarOverrides?.Where(pair => GameModeCommandPolicy.IsAllowedCvar(state.ModeId, pair.Key, pair.Value))
            .ToDictionary(pair => pair.Key, pair => pair.Value),
    };
    public static ServerActivityHeartbeat? ToServerActivity(ActiveGameModeState? coreState, string? waitingMode,
        string? hostedMode = null, MatchStage? hostedStage = null)
    {
        if (waitingMode is "deathmatch" or "warmup") return new(waitingMode, "waiting");
        if (IsMatchMode(hostedMode) && hostedStage is { } stage)
        {
            return stage switch
            {
                MatchStage.Staging or MatchStage.Warmup or MatchStage.ReadyCheck or MatchStage.GoingLive => new(hostedMode!, "warmup"),
                MatchStage.FirstHalf or MatchStage.Halftime or MatchStage.SecondHalf or
                    MatchStage.OvertimeHalftime or MatchStage.Overtime or MatchStage.Recovering => new(hostedMode!, "live"),
                MatchStage.Completed or MatchStage.Aborted => new(hostedMode!, "stopping"),
                _ => null,
            };
        }
        if (coreState is not { ModeId: { } id } || (id != InfectionMode && !IsMatchMode(id))) return null;
        return coreState.Lifecycle switch
        {
            GameModeLifecycleState.Warmup => new(id, "warmup"),
            GameModeLifecycleState.Live => new(id, "live"),
            GameModeLifecycleState.Stopping => new(id, "stopping"),
            _ => null,
        };
    }

    public static bool HasPlayableHostedMode(MatchStage stage) =>
        stage is MatchStage.Warmup or MatchStage.ReadyCheck or MatchStage.GoingLive or MatchStage.FirstHalf
            or MatchStage.Halftime or MatchStage.SecondHalf or MatchStage.OvertimeHalftime
            or MatchStage.Overtime or MatchStage.Recovering;

    public static bool CanPublishMatchTelemetry(bool localMatchActive, string? waitingMode,
        GameModeLifecycleState? coreLifecycle = null, bool hostedMatchActive = false, string? coreModeId = null) =>
        !localMatchActive && coreModeId != InfectionMode && waitingMode is not ("deathmatch" or "warmup") &&
        (hostedMatchActive || coreLifecycle is null or GameModeLifecycleState.Live or GameModeLifecycleState.Stopping);

    internal static bool CanStopWebStartedInfection(ICaorenCupGameModeRuntime? runtime, string? webStartedInfectionMatchId) =>
        webStartedInfectionMatchId is not null &&
        string.Equals(webStartedInfectionMatchId, ReadLocalInfectionMatchId(runtime), StringComparison.Ordinal);

    private static string? ReadLocalInfectionMatchId(ICaorenCupGameModeRuntime? runtime) =>
        runtime?.IsLocalMatchActive == true &&
        runtime.State is { ModeId: InfectionMode, MatchId: { Length: > 0 } matchId } ? matchId : null;

    public static GameModeResult Apply(ICaorenCupGameModeRuntime? runtime, string type, string modeId,
        IReadOnlyDictionary<string, string> overrides, int? warmupSeconds = null, string? mapName = null,
        string? currentMap = null)
    {
        string? webStartedInfectionMatchId = null;
        return Apply(runtime, type, modeId, overrides, ref webStartedInfectionMatchId, warmupSeconds, mapName, currentMap);
    }

    internal static GameModeResult Apply(ICaorenCupGameModeRuntime? runtime, string type, string modeId,
        IReadOnlyDictionary<string, string> overrides, ref string? webStartedInfectionMatchId,
        int? warmupSeconds = null, string? mapName = null, string? currentMap = null, string? settingsVersion = null)
    {
        if (runtime is null) return GameModeResult.Fail("模式管理尚未加载。");
        if (runtime.IsLocalMatchActive && (type != "GAME_MODE_STOP" || !CanStopWebStartedInfection(runtime, webStartedInfectionMatchId)))
            return GameModeResult.Fail("本地比赛运行中，不能远程切换模式。");
        if (modeId.Length > 0 && !GameModeCommandPolicy.IsAllowedMode(modeId)) return GameModeResult.Fail("该模式不支持远程操作。");
        if (type == "GAME_MODE_STOP")
        {
            var selectedMode = runtime.State.ModeId;
            if (!string.IsNullOrEmpty(selectedMode) && !GameModeCommandPolicy.IsAllowedMode(selectedMode))
                return GameModeResult.Fail("当前模式不支持远程操作。");
            return runtime.Stop();
        }
        var edit = type is "GAME_MODE_CONFIGURE" or "GAME_MODE_RESET";
        var shared = modeId is "random" or "chaos" ? runtime as ISharedEntertainmentSettings : null;
        if (edit && shared is null) return GameModeResult.Fail("当前模式不支持长期设置。");
        if (!edit && type is not ("GAME_MODE_SELECT" or "GAME_MODE_START")) return GameModeResult.Fail("未知模式操作。");
        if (!GameModeCommandPolicy.IsAllowedMode(modeId)) return GameModeResult.Fail("未知模式。");
        var descriptor = runtime.AvailableModes.FirstOrDefault(mode => mode.Id == modeId && mode.Available);
        if (descriptor is null) return GameModeResult.Fail($"模式未加载：{modeId}");
        if (modeId == InfectionMode && (!IsAdvertised(descriptor, currentMap) ||
            (!string.IsNullOrWhiteSpace(mapName) && !string.Equals(mapName, currentMap, StringComparison.OrdinalIgnoreCase))))
            return GameModeResult.Fail("生化只能在当前已启用的原版地图开赛，请先切图。");
        if (warmupSeconds is < 1 or > 300) return GameModeResult.Fail("热身秒数必须在1至300之间。");
        if (modeId is "random" or "chaos")
        {
            if (runtime.State.Lifecycle is GameModeLifecycleState.Warmup or GameModeLifecycleState.Live or GameModeLifecycleState.Stopping)
                return GameModeResult.Fail("热身或正式比赛开始后不能修改模式设置。");
            if (overrides.Any(pair => !GameModeCommandPolicy.IsAllowedCvar(modeId, pair.Key, pair.Value)))
                return GameModeResult.Fail("娱乐模式设置格式错误或超出范围。");
        }
        var validation = GameModeCvarValidator.Validate(descriptor, overrides, webSource: true);
        if (!validation.Success) return validation;
        var state = runtime.State;
        bool prepared = state.Lifecycle == GameModeLifecycleState.Lobby && state.ModeId == modeId;
        if (shared is not null && type == "GAME_MODE_SELECT" && shared.ReadEntertainment().RecoveryModes.Contains(modeId))
        {
            var recovery = shared.SelectForRecovery(modeId);
            return recovery.Success ? recovery with { Entertainment = shared.ReadEntertainment() } : recovery;
        }
        if (edit)
        {
            var snapshot = shared!.ReadEntertainment();
            var recovery = type == "GAME_MODE_RESET" && snapshot.RecoveryModes.Contains(modeId);
            if ((!snapshot.Modes.ContainsKey(modeId) && !recovery) || settingsVersion != $"{snapshot.Instance}:{snapshot.Revision}" ||
                (!prepared && state.ModeId is not null && state.Lifecycle != GameModeLifecycleState.Stopped))
                return GameModeResult.Fail("游戏服或玩法设置已变化，请刷新后重试。");
            if ((type == "GAME_MODE_RESET") != (overrides.Count == 0) || warmupSeconds is not null)
                return GameModeResult.Fail("修改与恢复请求不能混用。");
            if (recovery) return shared.ResetEntertainment(modeId);
        }
        // A start is not a second selection. The game may have edited the preparation
        // since the last heartbeat, so never re-send stale room defaults over it.
        if (type == "GAME_MODE_START" && state is { Lifecycle: GameModeLifecycleState.Lobby, ModeId: not null,
                CvarOverrides: not null } && !prepared)
            return GameModeResult.Fail("游戏内已选择其他模式，请刷新后再开赛。");
        if (!prepared)
        {
            var selected = runtime.SelectMode(modeId);
            if (!selected.Success) return selected;
        }
        if (shared is not null && type != "GAME_MODE_START")
        {
            // Selection, including old room echoes, is never an edit.
            var result = type switch
            {
                "GAME_MODE_CONFIGURE" => runtime.SetPreparation(overrides, null),
                "GAME_MODE_RESET" => shared.ResetEntertainment(modeId),
                _ => GameModeResult.Ok("已读取游戏服玩法设置。")
            };
            return result.Success && result.Entertainment is null ? result with { Entertainment = shared.ReadEntertainment() } : result;
        }
        if (type == "GAME_MODE_SELECT" || (!prepared && modeId is not ("random" or "chaos")))
        {
            var configured = runtime.SetPreparation(overrides, warmupSeconds);
            if (!configured.Success || type == "GAME_MODE_SELECT") return configured;
        }

        var started = runtime.Start(modeId == InfectionMode ? currentMap : mapName, prepared ? null : warmupSeconds);
        if (started.Success && modeId == InfectionMode && ReadLocalInfectionMatchId(runtime) is { } matchId)
            webStartedInfectionMatchId = matchId;
        return started;
    }

    public static bool MatchesProviderHeartbeat(PluginHeartbeatResponse? response, ActiveGameModeState? current, bool waitingActive = false)
    {
        // A fresh heartbeat from a waiting activity need not agree with the room's selected formal mode.
        if (waitingActive && current?.Lifecycle is not (GameModeLifecycleState.Warmup or GameModeLifecycleState.Live)) return true;
        if (current?.ModeId is not ("random" or InfectionMode) && response?.GameModeId is not ("random" or InfectionMode)) return true;
        return current is not null && response is not null && response.GameModeId == current.ModeId && response.GameModeRevision == current.Revision;
    }
}
