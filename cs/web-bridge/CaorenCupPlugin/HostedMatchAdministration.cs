using CaorenCup.Contracts;
using CaorenCup.Contracts.MatchRuntime;
using CounterStrikeSharp.API;

namespace CaorenCupPlugin;

public sealed partial class CaorenCupPlugin
{
    bool ICaorenCupHostedMatchAdministration.ControlsMatch =>
        _matchRuntimeBridge?.RequiresAuthority == true;

    string? ICaorenCupHostedMatchAdministration.ActiveModeId =>
        _matchRuntimeBridge is { RequiresAuthority: true } adapter &&
        GameModeBridgePolicy.HasPlayableHostedMode(adapter.Snapshot.Stage) ? adapter.ModeId ?? _runtimeModeId : null;

    MatchWarmup? ICaorenCupHostedMatchAdministration.ActiveWarmup => ReadHostedWarmup(_matchRuntimeBridge, _runtimeModeId);

    internal static MatchWarmup? ReadHostedWarmup(FormalMatchRuntime? adapter, string fallbackMode) =>
        adapter is { RequiresAuthority: true } &&
        adapter.Snapshot is { Stage: MatchStage.Warmup, MatchId: { Length: > 0 } matchId } &&
        (adapter.ModeId ?? fallbackMode) is { Length: > 0 } modeId ? new(matchId, modeId) : null;

    FirstRoundGuideMatch? ICaorenCupHostedMatchAdministration.LiveFirstRound
    {
        get
        {
            var adapter = _matchRuntimeBridge;
            if (adapter?.Snapshot is not { Stage: MatchStage.FirstHalf, CompletedRounds: 0, MatchId: { } matchId })
                return null;
            var roster = new HashSet<ulong>();
            foreach (var seat in adapter.CurrentRosterAssignments)
                if (ulong.TryParse(seat.SteamId, out var steamId) && steamId != 0) roster.Add(steamId);
            return new(matchId, adapter.ModeId ?? _runtimeModeId) { ParticipantRoster = roster };
        }
    }

    MatchAdminState ICaorenCupMatchAdministration.ReadMatchAdminState() => ReadHostedMatchAdminState();

    string ICaorenCupHostedMatchAdministration.ReadMatchStatus()
    {
        var adapter = _matchRuntimeBridge!;
        return DescribeHostedMatchStatus(adapter.Snapshot, adapter.ModeId ?? _runtimeModeId);
    }

    private MatchAdminState ReadHostedMatchAdminState()
    {
        var adapter = _matchRuntimeBridge!;
        var snapshot = adapter.Snapshot;
        var live = snapshot.Stage is MatchStage.FirstHalf or MatchStage.SecondHalf or MatchStage.Overtime;
        var round = live && (snapshot.CurrentRoundKey is not null || adapter.RestoreRetryRequired)
            ? snapshot.CompletedRounds + 1 : (int?)null;
        var backups = adapter.RestorePoints
            .Where(point => round is { } current && point.RoundNumber <= current
                && File.Exists(Path.Combine(Server.GameDirectory, "csgo", point.ValveBackupFile)))
            .Select(point => point.RoundNumber).Order().ToArray();
        return new MatchAdminState(
            new(snapshot.MatchId, snapshot.Revision, snapshot.RuntimeEpoch, round),
            DescribeHostedMatchStatus(snapshot, adapter.ModeId ?? _runtimeModeId),
            [],
            snapshot.Stage == MatchStage.Staging,
            live && !adapter.RestoreRetryRequired && snapshot.PauseState is not (MatchPauseState.RestorePending or MatchPauseState.Restoring),
            snapshot.PauseState != MatchPauseState.Running,
            adapter.RequiresAuthority,
            backups);
    }

    private static string DescribeHostedMatchStatus(MatchRuntimeSnapshot snapshot, string? modeId)
    {
        var mode = CaorenCupGameModeRegistry.Find(modeId)?.Descriptor.DisplayName ?? modeId ?? "未选择";
        var phase = snapshot.Stage switch
        {
            MatchStage.Disabled => "未启动",
            MatchStage.Staging => "配置就绪",
            MatchStage.Warmup => "热身中",
            MatchStage.ReadyCheck => "等待准备",
            MatchStage.GoingLive => "开赛中",
            MatchStage.Halftime or MatchStage.OvertimeHalftime => "换边",
            MatchStage.Recovering => "恢复中",
            MatchStage.Completed => "已结束",
            MatchStage.Aborted => "已终止",
            _ => "比赛中",
        };
        var pause = snapshot.PauseState switch
        {
            MatchPauseState.TacticalPaused or MatchPauseState.TechnicalPaused => " | 已暂停",
            MatchPauseState.RestorePending or MatchPauseState.Restoring => " | 回合恢复中",
            _ => string.Empty,
        };
        return $"当前模式：{mode} | 状态：{phase}{pause} | 比分：{snapshot.ScoreA}:{snapshot.ScoreB}";
    }

    GameModeResult ICaorenCupMatchAdministration.ApplyMatchAdminAction(MatchAdminRequest request)
    {
        var current = ReadHostedMatchAdminState();
        if (request.Expected is { } expected && expected != current.Stamp)
            return GameModeResult.Fail("比赛或回合已经变化，请重新选择。");
        if (request.Action == MatchAdminAction.RestoreRound
            && (request.Round is not { } round || !current.RestorableRounds.Contains(round)))
            return GameModeResult.Fail("本场没有可用的目标回合备份。");

        if (request.Action == MatchAdminAction.Stop)
        {
            var stopped = StopHostedMatch();
            return stopped.Ok ? GameModeResult.Ok(stopped.Message ?? string.Empty)
                : GameModeResult.Fail(stopped.Message ?? stopped.Code);
        }

        const string reason = "administrator";
        var seconds = _matchRuntimeBridge!.ConfiguredWarmupSeconds;
        var result = request.Action switch
        {
            MatchAdminAction.SelectMode => new(false, "ACTIVE_MATCH", "请先结束当前正式比赛，再选择模式。"),
            MatchAdminAction.Start => ApplyLocalRuntimeAction("begin_warmup", new Dictionary<string, object?> { ["warmupSeconds"] = seconds }),
            MatchAdminAction.Pause => ApplyLocalRuntimeAction("force_pause", new Dictionary<string, object?> { ["reason"] = reason }),
            MatchAdminAction.Resume => ApplyLocalRuntimeAction("force_unpause", new Dictionary<string, object?>()),
            MatchAdminAction.RestoreRound => ApplyLocalRuntimeAction("restore", new Dictionary<string, object?> { ["targetRound"] = request.Round }),
            _ => new(false, "UNKNOWN_ACTION", "无效的比赛操作。"),
        };
        if (!result.Ok) return GameModeResult.Fail(result.Message ?? result.Code);
        DispatchPendingAbilityRestore();
        RequestMatchStateHeartbeat();
        return GameModeResult.Ok(result.Message ?? string.Empty);
    }

    private MatchCommandResult StopHostedMatch()
    {
        if (_matchRuntimeBridge is not { RequiresAuthority: true } runtime)
            return new(false, "CONTROLLER_CONFLICT", "当前没有由正式比赛控制器管理的比赛。");

        // An operator can stop the current owner even if the web controller setting has changed.
        var result = runtime.Cleanup("administrator");
        if (!result.Ok) return result;
        ClearTeamAssignments();
        FinishFormalBindingAdmission();
        DispatchCaorenAbilityStop("aborted");
        RequestMatchStateHeartbeat();
        CaorenCupChat.PrintToChatAll("管理员已停止正式比赛。");
        return result;
    }
}
