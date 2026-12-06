using CaorenCup.Contracts;
using CaorenCup.Contracts.MatchRuntime;

namespace CaorenCupPlugin;

public sealed record ServerActivityHeartbeat(string ModeId, string Phase);

public static class GameModeBridgePolicy
{
    public static object? ToHeartbeatState(ActiveGameModeState? state) => state is null || !GameModeCommandPolicy.IsAllowedMode(state.ModeId) ? null : new
    {
        state.ModeId, Lifecycle = state.Lifecycle.ToString(), state.WarmupSeconds, state.Revision, state.Error,
    };
    public static ServerActivityHeartbeat? ToServerActivity(ActiveGameModeState? coreState, string? waitingMode,
        string? hostedMode = null, MatchStage? hostedStage = null)
    {
        if (waitingMode is "deathmatch" or "warmup") return new(waitingMode, "waiting");
        if (CaorenCupFirstRoundGuideAccess.SupportsMode(hostedMode ?? "") && hostedStage is { } stage)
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
        if (coreState is not { ModeId: { } id } || !CaorenCupFirstRoundGuideAccess.SupportsMode(id)) return null;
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
        GameModeLifecycleState? coreLifecycle = null, bool hostedMatchActive = false) =>
        !localMatchActive && waitingMode is not ("deathmatch" or "warmup") &&
        (hostedMatchActive || coreLifecycle is null or GameModeLifecycleState.Live or GameModeLifecycleState.Stopping);

    public static GameModeResult Apply(ICaorenCupGameModeRuntime? runtime, string type, string modeId,
        IReadOnlyDictionary<string, string> overrides, int? warmupSeconds = null, string? mapName = null)
    {
        if (runtime is null) return GameModeResult.Fail("模式管理尚未加载。");
        if (runtime.IsLocalMatchActive) return GameModeResult.Fail("本地比赛运行中，不接受网页模式操作。");
        if (modeId.Length > 0 && !GameModeCommandPolicy.IsAllowedMode(modeId)) return GameModeResult.Fail("该模式不接受网页操作。");
        if (type == "GAME_MODE_STOP")
        {
            var selectedMode = runtime.State.ModeId;
            if (!string.IsNullOrEmpty(selectedMode) && !GameModeCommandPolicy.IsAllowedMode(selectedMode))
                return GameModeResult.Fail("当前模式不接受网页操作。");
            return runtime.Stop();
        }
        if (type is not ("GAME_MODE_SELECT" or "GAME_MODE_START")) return GameModeResult.Fail("未知模式操作。");
        if (!GameModeCommandPolicy.IsAllowedMode(modeId)) return GameModeResult.Fail("未知模式。");
        var descriptor = runtime.AvailableModes.FirstOrDefault(mode => mode.Id == modeId && mode.Available);
        if (descriptor is null) return GameModeResult.Fail($"模式未加载：{modeId}");
        if (warmupSeconds is < 1 or > 300) return GameModeResult.Fail("热身秒数必须在1至300之间。");
        var validation = GameModeCvarValidator.Validate(descriptor, overrides, webSource: true);
        if (!validation.Success) return validation;
        var selected = runtime.SelectMode(modeId);
        if (!selected.Success) return selected;
        foreach (var item in overrides)
        {
            var result = runtime.SetOverride(item.Key, item.Value, webSource: true);
            if (!result.Success) return result;
        }
        return type == "GAME_MODE_START" ? runtime.Start(mapName, warmupSeconds) : selected;
    }

    public static bool MatchesRandomHeartbeat(PluginHeartbeatResponse? response, ActiveGameModeState? current, bool waitingActive = false)
    {
        // A fresh heartbeat from a waiting activity need not agree with the room's selected formal mode.
        if (waitingActive && current?.Lifecycle is not (GameModeLifecycleState.Warmup or GameModeLifecycleState.Live)) return true;
        if (current?.ModeId != "random" && response?.GameModeId != "random") return true;
        return current is not null && response is not null && response.GameModeId == current.ModeId && response.GameModeRevision == current.Revision;
    }
}
