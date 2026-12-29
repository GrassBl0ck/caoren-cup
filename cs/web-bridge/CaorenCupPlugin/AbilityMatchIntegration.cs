using System.Text.Json;
using System.Text.Json.Serialization;
using System.Net.Http.Json;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Admin;
using CaorenCup.Features;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;
using CaorenCup.Contracts;
using CaorenCup.Contracts.MatchRuntime;
using CaorenCupPlugin.MatchRuntime;
using CaorenCupPlugin.Practice;
namespace CaorenCupPlugin;
public sealed partial class CaorenCupPlugin
{
    internal static IReadOnlyList<string> MatchCompatibilityCommandNames { get; } =
    [
        "css_ready", "css_r", "css_unready", "css_ur", "css_notready", "css_start",
        "css_pause", "css_p", "css_tech", "css_tac", "css_unpause", "css_up", "css_forcepause", "css_fp",
        "css_forceunpause", "css_fup", "css_stop", "css_restore", "css_ccmatch",
        "css_prac", "css_exitprac", "css_rethrow", "css_last", "css_clear", "css_bot",
        "css_cbot", "css_nobots", "css_savenade", "css_loadnade", "css_deletenade",
        "css_ctspawn", "css_tspawn", "css_god", "css_impacts", "css_traj",
    ];
    private FormalMatchRuntime? _matchRuntimeBridge => (CaorenCupCoreAccess.TryGet() as ICaorenCupFormalMatch)?.FormalMatch;
    private PracticeRuntime? _practiceRuntime;
    private PracticeLineupStore? _practiceLineups;
    private readonly Dictionary<int, BridgeStatsCheckpoint> _bridgeStatsCheckpoints = [];
    private readonly PendingAbilitySync _pendingAbilitySync = new();
    private AbilityRuntimeProtocol.AbilityRuntimeEnvelope? _confirmedAbilityRuntimeIdentity;
    private bool _abilityModeRequired;
    private bool _abilitySyncConfirmed;
    private string _currentMatchController = string.Empty;
    private bool _webMatchRuntimeEnabled;
    private readonly object _practiceAuthorityOwner = new();
    private ICaorenCupGameModeRuntime? _practiceModes;
    private string? _previousWaitingMode;
    private string _runtimeModeId = "competitive";
    private bool RuntimeOwnsMatch => _matchRuntimeBridge?.RequiresAuthority == true
        || MatchRuntimeOwnership.IsRequested(_config.CaorenMatchRuntimeEnabled || IsManagedFormalInstance,
            _webMatchRuntimeEnabled, _runtimeModeId, _currentMatchController);
    private bool RequiresFormalAbilityRoster => _abilityModeRequired
        || string.Equals(_runtimeModeId, "ability", StringComparison.OrdinalIgnoreCase);

    private AbilityRuntimeProtocol.AbilityRuntimeEnvelope? ReadConfirmedAbilityIdentity()
    {
        var ability = CaorenCupAbilityAccess.TryGet();
        if (ability is null) return null;
        if (ability is not IConfirmedAbilityRosterSource source) return _confirmedAbilityRuntimeIdentity;
        return source.ConfirmedRoster is { } roster
            ? new("start", roster.MatchId, roster.Revision, roster.ContentDigest,
                Math.Max(1, _matchRuntimeBridge?.Snapshot.RuntimeEpoch ?? 1))
            : null;
    }

    private bool FormalAbilityGateOpen(bool required, string? matchId, int revision) =>
        AbilityRuntimeProtocol.HasConfirmedFormalRoster(required, _abilitySyncConfirmed,
            ReadConfirmedAbilityIdentity(), matchId, revision);

    private static bool IsManagedFormalInstance =>
        Guid.TryParseExact(Environment.GetEnvironmentVariable("CAOREN_FORMAL_MATCH_ID"), "D", out _);

    private void ReleasePracticeAuthorityIfIdle()
    {
        if (_practiceRuntime?.RequiresAuthority == true || !CaorenCupMatchAuthority.IsOwnedBy(_practiceAuthorityOwner)) return;
        CaorenCupPracticeState.EnterSleep();
        CaorenCupMatchAuthority.Release(_practiceAuthorityOwner);
        _practiceModes?.ResumeWaitingAfterHostedMatch(_previousWaitingMode);
        _practiceModes = null;
        _previousWaitingMode = null;
    }

    internal static JsonSerializerOptions CreatePluginJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return options;
    }

    private void RegisterMatchCompatibilityCommands()
    {
        foreach (var commandName in MatchCompatibilityCommandNames)
            AddCommand(commandName, "草台杯比赛/练习兼容命令", OnMatchCompatibilityCommand);

        // As for Core pause commands, route shared aliases before per-plugin callbacks.
        AddCommandListener(null, OnSharedPracticeCommand, HookMode.Pre);
        AddCommandListener("say", OnReadyChat, HookMode.Pre);
        AddCommandListener("say_team", OnReadyChat, HookMode.Pre);
    }

    private HookResult OnReadyChat(CCSPlayerController? player, CommandInfo command)
    {
        if (_matchRuntimeBridge?.IsActive != true || !IsRealPlayer(player) || command.ArgCount != 2)
            return HookResult.Continue;

        var text = (command.GetArg(1) ?? string.Empty).Trim();
        if (!text.StartsWith('.')
            || CoreConfig.PublicChatTrigger.Contains(".") || CoreConfig.SilentChatTrigger.Contains(".")
            || MatchCommandParser.Parse(text).Command is not { Kind: MatchCommandKind.Ready or MatchCommandKind.Unready } parsed)
            return HookResult.Continue;

        HandleMatchCommand(player, parsed);
        return HookResult.Continue;
    }

    private static bool IsSharedPracticeAlias(string name) =>
        name.Equals("css_god", StringComparison.OrdinalIgnoreCase)
        || name.Equals("css_last", StringComparison.OrdinalIgnoreCase);

    internal static bool OwnsSharedPracticeAlias(string name, int argCount, PracticeStage stage) =>
        stage == PracticeStage.Active && argCount == 1 && IsSharedPracticeAlias(name);

    private HookResult OnSharedPracticeCommand(CCSPlayerController? player, CommandInfo command)
    {
        if (_practiceRuntime is not { Stage: PracticeStage.Active } practice) return HookResult.Continue;
        var name = command.GetArg(0) ?? string.Empty;
        if (!OwnsSharedPracticeAlias(name, command.ArgCount, practice.Stage)) return HookResult.Continue;
        var parsed = PracticeCommandParser.Parse("." + name[4..]);
        if (parsed.Command is null) return HookResult.Continue;
        HandlePracticeCommand(player, command, parsed.Command);
        return HookResult.Stop;
    }

    private void OnMatchCompatibilityCommand(CCSPlayerController? player, CommandInfo command)
    {
        var commandName = (command.GetArg(0) ?? string.Empty).Trim();
        // Shared names not consumed above belong to SimpleAdmin (e.g. /god <player>).
        if (IsSharedPracticeAlias(commandName)) return;
        if (commandName.StartsWith("css_", StringComparison.OrdinalIgnoreCase)) commandName = commandName[4..];
        var arguments = Enumerable.Range(1, Math.Max(0, command.ArgCount - 1))
            .Select(command.ArgByIndex)
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value.Trim());
        var text = "." + commandName + (command.ArgCount > 1 ? " " + string.Join(' ', arguments) : string.Empty);

        var practice = PracticeCommandParser.Parse(text);
        if (practice.Ok && practice.Command is not null)
        {
            HandlePracticeCommand(player, command, practice.Command);
            return;
        }

        var match = MatchCommandParser.Parse(text);
        if (!match.Ok || match.Command is null)
        {
            ReplyToPlayer(player, $"[草台杯] 命令格式无效：{match.Code}");
            return;
        }
        HandleMatchCommand(player, match.Command);
    }

    private void HandlePracticeCommand(
        CCSPlayerController? player,
        CommandInfo command,
        ParsedPracticeCommand parsed)
    {
        if (parsed.Kind != PracticeCommandKind.Stop && !_config.CaorenMatchRuntimeEnabled)
        {
            ReplyToPlayer(player, "[草台杯] 练习模式未启用。");
            return;
        }
        if (_practiceRuntime is null)
        {
            ReplyToPlayer(player, "[草台杯] 练习运行时尚未初始化。");
            return;
        }
        var isAdmin = player is null || AdminManager.PlayerHasPermissions(player, "@css/root");
        if (parsed.Kind is PracticeCommandKind.Start or PracticeCommandKind.Stop or PracticeCommandKind.Clear
            or PracticeCommandKind.AddBot or PracticeCommandKind.AddCrouchedBot or PracticeCommandKind.RemoveBots
            or PracticeCommandKind.God or PracticeCommandKind.Impacts or PracticeCommandKind.Trajectory)
        {
            if (!isAdmin) { ReplyToPlayer(player,"[草台杯] 该全服练习操作仅管理员可用。");return; }
        }
        MatchCommandResult result;
        switch (parsed.Kind)
        {
            case PracticeCommandKind.Start:
                if (_practiceRuntime.RequiresAuthority)
                {
                    ReplyToPlayer(player, _practiceRuntime.Stage == PracticeStage.Active
                        ? "练习已开启。" : "练习尚未清理完成，请用 /exitprac 重试。");
                    return;
                }
                if (CaorenCupCoreAccess.TryGet()?.GameModes.State.Lifecycle is GameModeLifecycleState.Live or GameModeLifecycleState.Warmup
                    || CaorenCupPracticeState.IsPracticeActive || !CaorenCupMatchAuthority.TryAcquire(_practiceAuthorityOwner)) { ReplyToPlayer(player,"[草台杯] 其他模式正在控制比赛，不能开启练习。"); return; }
                if (CaorenCupCoreAccess.TryGet()?.GameModes is { } modes)
                {
                    var previous = modes.RunningWaitingMode?.Id;
                    var stopped = modes.SuspendWaitingForHostedMatch();
                    if (!stopped.Success || stopped.Pending)
                    {
                        result = new(false, "WAITING_MODE_STOP_FAILED", stopped.Message);
                        break;
                    }
                    _practiceModes = modes;
                    _previousWaitingMode = previous;
                }
                result = _practiceRuntime.Start(SafeMapName(), _matchRuntimeBridge?.RequiresAuthority == true,
                    () => _practiceModes?.ApplyHostedPreset("practice") == true);
                break;
            case PracticeCommandKind.Stop:
                if (!_practiceRuntime.RequiresAuthority)
                {
                    ReplyToPlayer(player, "练习尚未开启。");
                    return;
                }
                result = _practiceRuntime.Stop();
                break;
            case PracticeCommandKind.Rethrow:
                result = _practiceRuntime.RethrowLastGrenade();
                break;
            case PracticeCommandKind.Clear:
                result = _practiceRuntime.ClearGrenades();
                break;
            case PracticeCommandKind.AddBot:
            case PracticeCommandKind.AddCrouchedBot:
                result = _practiceRuntime.AddBot(parsed.Kind == PracticeCommandKind.AddCrouchedBot);
                break;
            case PracticeCommandKind.RemoveBots:
                result = _practiceRuntime.RemoveBots();
                break;
            case PracticeCommandKind.CounterTerroristSpawn:
                result = TeleportPracticePlayerToSpawn(player, PracticeSpawnSide.CounterTerrorist);
                break;
            case PracticeCommandKind.TerroristSpawn:
                result = TeleportPracticePlayerToSpawn(player, PracticeSpawnSide.Terrorist);
                break;
            case PracticeCommandKind.God:
                result = _practiceRuntime.SetGodMode(!_practiceRuntime.GodEnabled);
                break;
            case PracticeCommandKind.Impacts:
                result = _practiceRuntime.SetImpacts(!_practiceRuntime.ImpactsEnabled);
                break;
            case PracticeCommandKind.Trajectory:
                result = _practiceRuntime.SetTrajectory(!_practiceRuntime.TrajectoryEnabled);
                break;
            case PracticeCommandKind.Last:
            case PracticeCommandKind.SaveLineup:
            case PracticeCommandKind.LoadLineup:
            case PracticeCommandKind.DeleteLineup:
                if (!IsRealPlayer(player)) { ReplyToPlayer(player, "[草台杯] 点位命令只能由游戏内玩家执行。"); return; }
                _ = HandlePracticeLineupCommandAsync(player!, parsed);
                return;
            default:
                result = new(false, "UNKNOWN_PRACTICE_COMMAND");
                break;
        }
        if (_practiceRuntime.RequiresAuthority) CaorenCupPracticeState.EnterPractice();
        ReleasePracticeAuthorityIfIdle();
        var announcement = result.Ok ? parsed.Kind switch
        {
            PracticeCommandKind.Start => "练习已开启。",
            PracticeCommandKind.Stop => "练习已结束。",
            PracticeCommandKind.Clear => "已清除练习烟雾和燃烧区域。",
            PracticeCommandKind.AddBot => "已请求添加练习机器人。",
            PracticeCommandKind.AddCrouchedBot => "已请求添加机器人并开启机器人蹲下。",
            PracticeCommandKind.RemoveBots => "已请求移除机器人。",
            PracticeCommandKind.God => _practiceRuntime.GodEnabled ? "已请求开启练习无敌。" : "已请求关闭练习无敌。",
            PracticeCommandKind.Impacts => _practiceRuntime.ImpactsEnabled ? "已开启弹着点显示。" : "已关闭弹着点显示。",
            PracticeCommandKind.Trajectory => _practiceRuntime.TrajectoryEnabled ? "已开启投掷物轨迹预览。" : "已关闭投掷物轨迹预览。",
            _ => null
        } : null;
        if (announcement is not null) PrintToAllPlayers(announcement);
        else if (result.Ok) ReplyToPlayer(player, parsed.Kind == PracticeCommandKind.Rethrow
            ? "已请求重投上一颗投掷物。" : "已传送到出生点。");
        else ReplyToPlayer(player, string.IsNullOrWhiteSpace(result.Message)
            ? $"练习操作失败：{result.Code}。" : result.Message);
    }

    private MatchCommandResult TeleportPracticePlayerToSpawn(
        CCSPlayerController? player,
        PracticeSpawnSide side)
    {
        if (_practiceRuntime?.Stage != PracticeStage.Active)
            return new(false, "PRACTICE_INACTIVE", "练习模式尚未开启。");
        if (!IsRealPlayer(player) || !player!.PawnIsAlive)
            return new(false, "PLAYER_REQUIRED", "请在游戏内存活时使用出生点传送。");
        var designerName = side == PracticeSpawnSide.CounterTerrorist
            ? "info_player_counterterrorist"
            : "info_player_terrorist";
        var spawn = Utilities.FindAllEntitiesByDesignerName<CBaseEntity>(designerName)
            .FirstOrDefault(entity => entity.IsValid && entity.AbsOrigin is not null);
        var pawn = player!.PlayerPawn?.Value;
        if (spawn?.AbsOrigin is null || pawn is not { IsValid: true })
            return new(false, "SPAWN_NOT_FOUND", "当前地图没有找到对应出生点。");
        pawn.Teleport(
            new Vector(spawn.AbsOrigin.X, spawn.AbsOrigin.Y, spawn.AbsOrigin.Z),
            spawn.AbsRotation,
            new Vector(0, 0, 0));
        return new(true, "TELEPORTED");
    }

    private async Task HandlePracticeLineupCommandAsync(
        CCSPlayerController player,
        ParsedPracticeCommand parsed)
    {
        var mapName = SafeMapName();
        if (_practiceLineups is null || _practiceRuntime?.Session is not { } session
            || _practiceRuntime.MapName != mapName || player.UserId is not int userId || userId < 0)
        {
            ReplyToPlayer(player, "请在练习开启并完成连接后使用点位命令。");
            return;
        }
        var slot = player.Slot;
        var target = new PracticeLineupTarget(session, mapName, player.SteamID, userId, player.EntityHandle.Raw);
        var steamId = target.SteamId.ToString();
        var pawnHandle = player.PlayerPawn.Raw;
        if (parsed.Kind == PracticeCommandKind.LoadLineup && !player.PawnIsAlive)
        {
            ReplyToPlayer(player, "请在存活时加载点位。");
            return;
        }

        // Resolve the slot again on the game thread. Never carry the old native wrapper across I/O.
        void Complete(Func<CCSPlayerController, string> action) => Server.NextFrame(() =>
        {
            if (_isUnloading || !_config.CaorenMatchRuntimeEnabled || _practiceRuntime is null) return;
            try
            {
                var current = Utilities.GetPlayerFromSlot(slot);
                if (!IsRealPlayer(current) || current!.Connected != PlayerConnectedState.Connected
                    || !target.IsCurrent(_practiceRuntime, SafeMapName(), current.SteamID,
                        current.UserId, current.EntityHandle.Raw)) return;
                CaorenCupChat.PrintToChat(current, action(current));
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "Practice lineup completion failed.");
            }
        });
        try
        {
            if (parsed.Kind == PracticeCommandKind.Last)
            {
                var lineups = await _practiceLineups.ListAsync(steamId, mapName);
                Complete(_ => lineups.Count == 0
                    ? "当前地图还没有保存点位。"
                    : "已保存点位：" + string.Join("、", lineups.Select(item => $"{item.Id}({item.Name})")));
                return;
            }
            if (parsed.Kind == PracticeCommandKind.SaveLineup)
            {
                var pawn = player.PlayerPawn?.Value;
                if (!player.PawnIsAlive || pawn?.AbsOrigin is null || pawn.EyeAngles is null)
                {
                    ReplyToPlayer(player, "请在存活时保存点位。");
                    return;
                }
                var name = parsed.Arguments[0];
                var id = "lineup-" + Guid.NewGuid().ToString("N")[..12];
                var grenade = PlayerEquipment(player).ActiveWeapon.Replace("weapon_", string.Empty, StringComparison.OrdinalIgnoreCase);
                await _practiceLineups.SaveAsync(steamId, mapName, new PracticeLineup(
                    id,
                    name,
                    null,
                    string.IsNullOrWhiteSpace(grenade) ? "smokegrenade" : grenade,
                    pawn.AbsOrigin.X,
                    pawn.AbsOrigin.Y,
                    pawn.AbsOrigin.Z,
                    pawn.EyeAngles.X,
                    pawn.EyeAngles.Y));
                Complete(_ => $"已保存点位 {id}：{name}");
                return;
            }
            var lineupId = parsed.Arguments[0];
            if (parsed.Kind == PracticeCommandKind.DeleteLineup)
            {
                var removed = await _practiceLineups.DeleteAsync(steamId, mapName, lineupId);
                Complete(_ => removed ? "点位已删除。" : "未找到该点位。");
                return;
            }
            var lineup = (await _practiceLineups.ListAsync(steamId, mapName)).FirstOrDefault(item => item.Id == lineupId);
            Complete(current =>
            {
                if (lineup is null) return "未找到该点位。";
                if (!current.PawnIsAlive || current.PlayerPawn.Raw != pawnHandle
                    || current.PlayerPawn.Value is not { IsValid: true } pawn)
                    return "角色已变化，请在存活时重新加载点位。";
                pawn.Teleport(
                    new Vector(lineup.X, lineup.Y, lineup.Z),
                    new QAngle(lineup.Pitch, lineup.Yaw, 0),
                    new Vector(0, 0, 0));
                return $"已加载点位：{lineup.Name}";
            });
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Practice lineup command failed.");
            Complete(_ => "点位操作失败。");
        }
    }

    private void HandleMatchCommand(CCSPlayerController? player, ParsedMatchCommand parsed)
    {
        if (_matchRuntimeBridge is null)
        {
            ReplyToPlayer(player, "[草台杯] 比赛运行时尚未初始化。");
            return;
        }
        var isAdmin = player is null || AdminManager.PlayerHasPermissions(player, "@css/root");
        var steamId = IsRealPlayer(player) ? player!.SteamID.ToString() : string.Empty;
        if (parsed.Kind is MatchCommandKind.Ready or MatchCommandKind.Unready or MatchCommandKind.Start)
            RefreshRuntimeRosterPlayers();
        var roster = ResolveRuntimeRoster(player);
        MatchCommandResult result;

        switch (parsed.Kind)
        {
            case MatchCommandKind.Ready:
            case MatchCommandKind.Unready:
                if (!IsRealPlayer(player)) { ReplyToPlayer(player, "[草台杯] Ready 只能由正式玩家执行。"); return; }
                ObserveRuntimePlayer(player!);
                result = ApplyLocalRuntimeAction("set_ready", new Dictionary<string, object?>
                {
                    ["steamId"] = steamId,
                    ["ready"] = parsed.Kind == MatchCommandKind.Ready,
                });
                if (result.Ok)
                {
                    TryStartReadyMatch();
                    RequestMatchStateHeartbeat();
                }
                break;
            case MatchCommandKind.Start:
                if (!isAdmin) { ReplyToPlayer(player, "[草台杯] 只有管理员可以强制开赛。"); return; }
                result = ApplyLocalRuntimeAction("begin_going_live", new Dictionary<string, object?>
                {
                    ["force"] = parsed.Arguments.Contains("confirm", StringComparer.OrdinalIgnoreCase),
                });
                break;
            case MatchCommandKind.Pause:
                if (!isAdmin) { ReplyToPlayer(player, "[草台杯] /pause (/p) 仅管理员可用；玩家请使用 /tac 或 /tech。"); return; }
                result = ApplyLocalRuntimeAction("force_pause", new Dictionary<string, object?>
                {
                    ["reason"] = "administrator",
                    ["requestedAt"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                });
                break;
            case MatchCommandKind.TechnicalPause:
                if (roster is null) { ReplyToPlayer(player, "[草台杯] 无法识别你所属的 A/B 队。"); return; }
                result = ApplyLocalRuntimeAction("technical_pause", new Dictionary<string, object?>
                {
                    ["reason"] = "player technical pause",
                    ["requestedAt"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                });
                break;
            case MatchCommandKind.TacticalPause:
                if (roster is null) { ReplyToPlayer(player, "[草台杯] 无法识别你所属的 A/B 队。"); return; }
                result = ApplyLocalRuntimeAction("tactical_pause", new Dictionary<string, object?>
                {
                    ["roster"] = roster.Value.ToString(),
                    ["requestedAt"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                });
                break;
            case MatchCommandKind.Unpause:
                if (!isAdmin) { ReplyToPlayer(player, "[草台杯] /unpause (/up) 仅管理员可用，请联系管理员恢复比赛。"); return; }
                result = ApplyLocalRuntimeAction("force_unpause", new Dictionary<string, object?>());
                break;
            case MatchCommandKind.ForcePause:
                if (!isAdmin) { ReplyToPlayer(player, "[草台杯] 只有管理员可以强制暂停。"); return; }
                result = ApplyLocalRuntimeAction("force_pause", new Dictionary<string, object?>
                {
                    ["reason"] = "administrator",
                    ["requestedAt"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                });
                break;
            case MatchCommandKind.ForceUnpause:
                if (!isAdmin) { ReplyToPlayer(player, "[草台杯] 只有管理员可以强制恢复。"); return; }
                result = ApplyLocalRuntimeAction("force_unpause", new Dictionary<string, object?>());
                break;
            case MatchCommandKind.Stop:
                roster = _matchRuntimeBridge.CaptainRosterForSteamId(steamId);
                if (roster is null) { ReplyToPlayer(player, "[草台杯] 只有双方队长可以确认 /stop。"); return; }
                result = ApplyLocalRuntimeAction("stop", new Dictionary<string, object?>
                {
                    ["roster"] = roster.Value.ToString(),
                    ["requestedAt"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                });
                break;
            case MatchCommandKind.Restore:
                if (!isAdmin) { ReplyToPlayer(player, "[草台杯] 只有管理员可以恢复指定回合。"); return; }
                var round = int.Parse(parsed.Arguments[0]);
                if (!parsed.Arguments.Contains("confirm", StringComparer.OrdinalIgnoreCase))
                {
                    ReplyToPlayer(player, $"[草台杯] 请再次输入 /restore {round} confirm 确认恢复。");
                    return;
                }
                result = ApplyLocalRuntimeAction("restore", new Dictionary<string, object?> { ["targetRound"] = round });
                break;
            case MatchCommandKind.CcMatch:
                HandleCcMatchCommand(player, parsed);
                return;
            default:
                ReplyToPlayer(player, "[草台杯] 该命令属于练习模式或尚不适用于当前比赛。");
                return;
        }

        DispatchPendingAbilityRestore();
        if (result.Ok && parsed.Kind == MatchCommandKind.Stop && result.Code == "WAITING_FOR_OTHER_CAPTAIN")
            PrintToAllPlayers("[草台杯] 已收到一队 /stop，等待另一队队长确认。");
        ReplyToPlayer(player, $"[草台杯] {result.Code}{(string.IsNullOrWhiteSpace(result.Message) ? string.Empty : "：" + result.Message)}");
    }

    private void HandleCcMatchCommand(CCSPlayerController? player, ParsedMatchCommand parsed)
    {
        if (player is not null && !AdminManager.PlayerHasPermissions(player, "@css/root"))
        {
            ReplyToPlayer(player, "[草台杯] 只有管理员可以使用 /ccmatch。");
            return;
        }
        var subcommand = parsed.Arguments.FirstOrDefault() ?? "status";
        if (subcommand == "status")
        {
            var snapshot = _matchRuntimeBridge?.Snapshot ?? MatchRuntimeSnapshot.Empty;
            ReplyToPlayer(player, $"[草台杯] {snapshot.Stage} A {snapshot.ScoreA}:{snapshot.ScoreB} B，epoch {snapshot.RuntimeEpoch}，暂停 {snapshot.PauseState}，待清理 {_matchRuntimeBridge?.PendingCleanup == true}");
            return;
        }
        var action = subcommand switch
        {
            "start" => ".start" + (parsed.Arguments.Contains("confirm") ? " confirm" : string.Empty),
            "pause" => ".forcepause",
            "abort" => string.Empty,
            "restore" => ".restore " + string.Join(' ', parsed.Arguments.Skip(1)),
            _ => string.Empty,
        };
        if (!string.IsNullOrEmpty(action))
        {
            var reparsed = MatchCommandParser.Parse(action);
            if (reparsed.Ok && reparsed.Command is not null) HandleMatchCommand(player, reparsed.Command);
            return;
        }
        if (subcommand == "abort")
        {
            var result = StopHostedMatch();
            ReplyToPlayer(player, $"[草台杯] {result.Code}");
            return;
        }
        ReplyToPlayer(player, "[草台杯] 未知 /ccmatch 子命令。");
    }

    private MatchCommandResult ApplyLocalRuntimeAction(string action, IReadOnlyDictionary<string, object?> values)
    {
        if (!RuntimeOwnsMatch || _matchRuntimeBridge is null) return new(false, "FEATURE_DISABLED", "当前未启用草台杯自有比赛运行时，该命令不能控制当前比赛。");
        if (!MatchRuntimeOwnership.CanClaim(RuntimeOwnsMatch,
            CaorenCupCoreAccess.TryGet()?.GameModes.State.Lifecycle,CaorenCupPracticeState.IsPracticeActive))
            return new(false,"CONTROLLER_CONFLICT");
        if (!_matchRuntimeBridge.RequiresAuthority)
            return new(false, "CONTROLLER_CONFLICT", "当前没有由正式比赛控制器管理的比赛。");
        var snapshot = _matchRuntimeBridge.Snapshot;
        var payload = new Dictionary<string, object?>(values)
        {
            ["action"] = action,
            ["matchId"] = snapshot.MatchId,
            ["revision"] = snapshot.Revision,
            ["runtimeEpoch"] = snapshot.RuntimeEpoch,
        };
        if (action == "begin_going_live")
            payload["abilitySyncConfirmed"] = FormalAbilityGateOpen(RequiresFormalAbilityRoster, snapshot.MatchId, snapshot.Revision);
        var result = _matchRuntimeBridge.ApplyWebCommand(
            JsonSerializer.SerializeToElement(payload, _jsonOptions),
            RuntimeOwnsMatch,
            _currentMatchController);
        if (result.Ok && result.Code == "RESTORE_REQUESTED")
            CaorenCupChat.PrintToChatAll(result.Message);
        else if (result.Code == "UNPAUSED")
            PrintToAllPlayers("已请求恢复比赛。");
        else if (result.Ok && action is "begin_going_live" or "force_pause" or "restore" or "substitute")
            PrintToAllPlayers($"[草台杯] 比赛运行时操作已生效：{action}。");
        if (result.Ok && action == "substitute")
        {
            SyncRuntimeRosterAssignmentsFromAdapter();
            DispatchAbilitySubstitution(values);
        }
        return result;
    }

    private bool _matchStateHeartbeatScheduled;

    private void RequestMatchStateHeartbeat()
    {
        if (_matchStateHeartbeatScheduled || _isUnloading) return;
        _matchStateHeartbeatScheduled = true;
        Server.NextFrame(() =>
        {
            _matchStateHeartbeatScheduled = false;
            if (!_isUnloading) _ = SendHeartbeatAsync();
        });
    }

    private readonly HostedTacticalPause _tacticalPause = new();

    private void TickHostedTacticalPause()
    {
        if (_matchRuntimeBridge is not { IsActive: true } runtime
            || runtime.Snapshot.PauseState != MatchPauseState.TacticalPaused) return;

        var rules = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules")
            .FirstOrDefault()?.GameRules;
        if (!_tacticalPause.IsDue(runtime, rules is { MatchWaitingForResume: true, FreezePeriod: true },
            Server.EngineTime)) return;
        var result = ApplyLocalRuntimeAction("force_unpause", new Dictionary<string, object?>());
        if (result.Ok) RequestMatchStateHeartbeat();
    }

    private void TryStartReadyMatch()
    {
        if (_matchRuntimeBridge is null) return;
        if (_matchRuntimeBridge.ExpirePendingRestore())
        {
            CaorenCupChat.PrintToChatAll("恢复回合未收到 CS2 确认，比赛保持技术暂停，请管理员重新恢复回合。");
            RequestMatchStateHeartbeat();
        }
        if (_matchRuntimeBridge.TryFinishWarmup()) RequestMatchStateHeartbeat();
        var snapshot = _matchRuntimeBridge.Snapshot;
        if (!_matchRuntimeBridge.CanAutomaticallyStart(FormalAbilityGateOpen(RequiresFormalAbilityRoster, snapshot.MatchId, snapshot.Revision))) return;
        var result = ApplyLocalRuntimeAction("begin_going_live", new Dictionary<string, object?>
        {
            ["force"] = false,
        });
        if (result.Ok) RequestMatchStateHeartbeat();
    }

    private void ApplyRuntimeRosterAssignments(JsonElement payload)
    {
        if (!payload.TryGetProperty("seats", out var seats) || seats.ValueKind != JsonValueKind.Array) return;
        var initialSide = payload.TryGetProperty("teamAInitialSide", out var sideElement)
            ? sideElement.GetString() ?? "CT"
            : "CT";
        _teamAssignments.Clear();
        foreach (var seat in seats.EnumerateArray())
        {
            if (!seat.TryGetProperty("steamId", out var steamElement)
                || !seat.TryGetProperty("roster", out var rosterElement)) continue;
            var steamId = steamElement.GetString()?.Trim();
            var roster = rosterElement.GetString()?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(steamId)) continue;
            _teamAssignments[steamId] = ResolveRuntimeAssignmentSide(roster, initialSide) == "CT"
                ? CsTeam.CounterTerrorist
                : CsTeam.Terrorist;
        }
        _teamLockEnabled = _teamAssignments.Count > 0;
        Server.NextFrame(() =>
        {
            if (!_isUnloading) EnforceTeamAssignments();
        });
    }

    private void SyncRuntimeRosterAssignmentsFromAdapter()
    {
        if (_matchRuntimeBridge is null) return;
        _teamAssignments.Clear();
        foreach (var assignment in _matchRuntimeBridge.CurrentRosterAssignments)
            _teamAssignments[assignment.SteamId] = assignment.Side == EngineSide.CounterTerrorist
                ? CsTeam.CounterTerrorist
                : CsTeam.Terrorist;
        _teamLockEnabled = _teamAssignments.Count > 0;
        _teamAssignmentBypass.Clear();
    }

    private void ObserveRuntimePlayer(CCSPlayerController player)
    {
        var side = TeamName(player.TeamNum);
        ApplyLocalRuntimeAction("observe_player", new Dictionary<string, object?>
        {
            ["steamId"] = player.SteamID.ToString(),
            ["side"] = side,
            ["connected"] = true,
        });
    }

    private void RefreshRuntimeRosterPlayers()
    {
        if (_matchRuntimeBridge is null) return;
        var players = Utilities.GetPlayers()
            .Where(IsRealPlayer)
            .Select(player =>
            {
                var side = TeamName(player.TeamNum);
                EngineSide? engineSide = side == "CT"
                    ? EngineSide.CounterTerrorist
                    : side == "T" ? EngineSide.Terrorist : null;
                return (Player: player, Side: engineSide);
            })
            .Where(item => item.Side is not null)
            .Select(item => (item.Player.SteamID.ToString(), item.Side!.Value))
            .ToArray();
        _matchRuntimeBridge.RefreshRosterPlayers(players);
    }

    private RosterSide? ResolveRuntimeRoster(CCSPlayerController? player)
    {
        if (!IsRealPlayer(player) || _matchRuntimeBridge is null) return null;
        var side = TeamName(player!.TeamNum);
        if (side is not ("CT" or "T")) return null;
        var playerSide = side == "CT" ? EngineSide.CounterTerrorist : EngineSide.Terrorist;
        return playerSide == _matchRuntimeBridge.Snapshot.TeamAEngineSide ? RosterSide.A : RosterSide.B;
    }

    private void DispatchAbilitySubstitution(IReadOnlyDictionary<string, object?> values)
    {
        var confirmed = ReadConfirmedAbilityIdentity();
        var snapshot = _matchRuntimeBridge?.Snapshot;
        if (confirmed is null || snapshot is null) return;
        var envelope = confirmed with
        {
            Action = "substitute",
            RuntimeEpoch = snapshot.RuntimeEpoch,
            RoundKey = snapshot.CurrentRoundKey,
            SeatId = values.GetValueOrDefault("seatId")?.ToString(),
            SteamId = values.GetValueOrDefault("steamId")?.ToString(),
        };
        var command = new PluginCommand
        {
            Type = AbilityRuntimeProtocol.WebCommandType,
            Payload = JsonSerializer.SerializeToElement(envelope, _jsonOptions),
        };
        try
        {
            var internalCommand = AbilityRuntimeProtocol.BuildInternalCommand(command);
            Server.ExecuteCommand($"{internalCommand.Name} {internalCommand.Argument}");
        }
        catch (AbilityRuntimeProtocolException ex)
        {
            Logger.LogError(ex, "Failed to dispatch ability substitution.");
        }
    }

    private void DispatchPendingAbilityRestore()
    {
        var pending = _matchRuntimeBridge?.TakePendingAbilityRestore();
        var persistedStats = _matchRuntimeBridge?.TakePendingBridgeStatsRestore();
        var confirmed = ReadConfirmedAbilityIdentity();
        if (pending is null) return;
        SyncRuntimeRosterAssignmentsFromAdapter();
        if (persistedStats is not null) RestoreBridgeStatsCheckpoint(persistedStats, pending.CheckpointId);
        else RestoreBridgeStatsCheckpoint(pending.CheckpointId);
        if (confirmed is null) return;
        var envelope = confirmed with
        {
            Action = "restore",
            RuntimeEpoch = pending.RuntimeEpoch,
            RoundKey = pending.RoundKey,
            CheckpointId = pending.CheckpointId,
            SeatId = null,
            SteamId = null,
            Outcome = null,
        };
        var command = new PluginCommand
        {
            Type = AbilityRuntimeProtocol.WebCommandType,
            Payload = JsonSerializer.SerializeToElement(envelope, _jsonOptions),
        };
        try
        {
            var internalCommand = AbilityRuntimeProtocol.BuildInternalCommand(command);
            Server.ExecuteCommand($"{internalCommand.Name} {internalCommand.Argument}");
        }
        catch (AbilityRuntimeProtocolException ex)
        {
            Logger.LogError(ex, "Failed to dispatch ability restore.");
        }
    }

    private void CaptureBridgeStatsCheckpoint()
    {
        var snapshot = _matchRuntimeBridge?.Snapshot;
        if (snapshot is null) return;
        var roundNumber = Math.Max(1, snapshot.CompletedRounds + 1);
        // A replay reuses round numbers but must publish checkpoints for the new timeline.
        if (_bridgeStatsCheckpoints.TryGetValue(roundNumber, out var prior)
            && prior.RuntimeEpoch == snapshot.RuntimeEpoch) return;
        var stats = CapturePlayerStats();
        _bridgeStatsCheckpoints[roundNumber] = BridgeStatsCheckpoint.Capture(
            roundNumber,
            snapshot.RuntimeEpoch,
            stats);
        _matchRuntimeBridge?.AttachBridgeStatsCheckpoint(roundNumber, stats);
    }

    private void RestoreBridgeStatsCheckpoint(
        IReadOnlyDictionary<string, BridgePlayerStats> persistedStats,
        string checkpointId)
    {
        var tail = checkpointId.Split('-').LastOrDefault();
        if (!int.TryParse(tail, out var roundNumber)) return;
        ApplyPlayerStats(persistedStats);
        _currentRound = Math.Max(0, roundNumber - 1);
    }
    private void RestoreBridgeStatsCheckpoint(string checkpointId)
    {
        var tail = checkpointId.Split('-').LastOrDefault();
        if (!int.TryParse(tail, out var roundNumber)
            || !_bridgeStatsCheckpoints.TryGetValue(roundNumber, out var checkpoint)) return;
        var restored = new Dictionary<string, BridgePlayerStats>(StringComparer.Ordinal);
        checkpoint.RestoreTo(restored);
        ApplyPlayerStats(restored);
        _currentRound = Math.Max(0, roundNumber - 1);
    }

    private Dictionary<string, BridgePlayerStats> CapturePlayerStats() => _stats.ToDictionary(
        pair => pair.Key,
        pair => new BridgePlayerStats(pair.Value.Name, pair.Value.Kills, pair.Value.Deaths, pair.Value.Assists, pair.Value.Damage),
        StringComparer.Ordinal);

    private void ApplyPlayerStats(IReadOnlyDictionary<string, BridgePlayerStats> snapshot)
    {
        _stats.Clear();
        foreach (var pair in snapshot)
        {
            _stats[pair.Key] = new LocalPlayerStats
            {
                Name = pair.Value.Name,
                Kills = pair.Value.Kills,
                Deaths = pair.Value.Deaths,
                Assists = pair.Value.Assists,
                Damage = pair.Value.Damage,
            };
        }
    }

    private void DispatchCaorenAbilityStop(string reason)
    {
        var confirmed = ReadConfirmedAbilityIdentity();
        var snapshot = _matchRuntimeBridge?.Snapshot;
        if (confirmed is null || snapshot is null || confirmed.MatchId != snapshot.MatchId
            || confirmed.Revision != snapshot.Revision) return;
        var envelope = confirmed with
        {
            Action = "stop",
            RuntimeEpoch = snapshot.RuntimeEpoch,
            RoundKey = snapshot.CurrentRoundKey,
            SeatId = null,
            SteamId = null,
            Outcome = null,
            CheckpointId = null,
        };
        var command = new PluginCommand
        {
            Type = AbilityRuntimeProtocol.WebCommandType,
            Payload = JsonSerializer.SerializeToElement(envelope, _jsonOptions),
        };
        try
        {
            var internalCommand = AbilityRuntimeProtocol.BuildInternalCommand(command);
            Server.ExecuteCommand($"{internalCommand.Name} {internalCommand.Argument}");
            Logger.LogInformation("Requested ability runtime stop after Caoren match completion: {Reason}", reason);
        }
        catch (AbilityRuntimeProtocolException ex)
        {
            Logger.LogError(ex, "Failed to stop ability runtime after Caoren match completion.");
        }
    }

    private void DispatchCaorenAbilityRoundStart(bool firstRound)
    {
        var confirmed = ReadConfirmedAbilityIdentity();
        var snapshot = _matchRuntimeBridge?.Snapshot;
        if (confirmed is null || snapshot is null) return;
        try
        {
            var command = AbilityRuntimeProtocol.BuildAuthoritativeRoundCommand(confirmed, snapshot, firstRound);
            Server.ExecuteCommand($"{command.Name} {command.Argument}");
        }
        catch (AbilityRuntimeProtocolException ex)
        {
            Logger.LogError(ex, "Failed to dispatch authoritative ability round command.");
        }
    }

    private static bool ShouldUseCaorenMatchRuntime(
        bool enabled,
        string? matchController,
        MatchStage stage) =>
        enabled
        && string.Equals(matchController, "caoren", StringComparison.OrdinalIgnoreCase)
        && stage is not MatchStage.Disabled and not MatchStage.Completed and not MatchStage.Aborted;

    internal static bool IsPracticeBlockingMatchAction(PracticeStage practiceStage, string? action) =>
        practiceStage is not PracticeStage.Inactive
        && action is "load" or "begin_warmup" or "begin_ready_check" or "begin_going_live";

    internal static string ResolveRuntimeAssignmentSide(string roster, string teamAInitialSide) =>
        string.Equals(roster, "A", StringComparison.OrdinalIgnoreCase)
            ? string.Equals(teamAInitialSide, "T", StringComparison.OrdinalIgnoreCase) ? "T" : "CT"
            : string.Equals(teamAInitialSide, "T", StringComparison.OrdinalIgnoreCase) ? "CT" : "T";

    private async Task<bool> ApplyAbilitySyncCommandAsync(HeartbeatPluginCommand heartbeatCommand)
    {
        await Task.CompletedTask;
        if (CaorenCupAbilityAccess.TryGet() is null) return true;
        if (!ShouldProcessPluginContinuation(_isUnloading)) return false;
        if (!IsHeartbeatCommandSourceCurrent(heartbeatCommand)) return true;

        IReadOnlyList<AbilitySyncInternalCommand> commands;
        AbilitySyncProtocol.AbilitySyncBeginEnvelope begin;
        try
        {
            commands = AbilitySyncProtocol.BuildInternalCommands(heartbeatCommand.Command);
            begin = AbilitySyncProtocol.Decode<AbilitySyncProtocol.AbilitySyncBeginEnvelope>(commands[0].Argument);
        }
        catch (AbilitySyncProtocolException ex)
        {
            Logger.LogWarning(ex, "Rejected malformed ability sync command from web queue.");
            return true;
        }

        if (begin.MatchId != heartbeatCommand.HeartbeatMatchId || begin.MatchId != _currentMatchId)
        {
            Logger.LogWarning("Ignored ability sync for another match: {MatchId}", begin.MatchId);
            return true;
        }
        _pendingAbilitySync.Begin(begin, heartbeatCommand.BarrierGeneration);
        try
        {
            _ = PostAbilitySyncProgressAsync(begin);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Failed to report ability sync validation progress; continuing internal transaction.");
        }

        foreach (var internalCommand in commands)
        {
            if (!ShouldProcessPluginContinuation(_isUnloading)) return false;
            Server.ExecuteCommand($"{internalCommand.Name} {internalCommand.Argument}");
        }
        return true;
    }

    private void OnAbilitySyncAckCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (player is not null) return;
        if (info.ArgCount < 2) return;
        try
        {
            var ack = AbilitySyncProtocol.Decode<AbilitySyncFinalAckEnvelope>(info.GetArg(1));
            if (_pendingAbilitySync.TakeMatching(ack, _heartbeatResponseOrder) is not { } expected)
            {
                Logger.LogWarning("Ignored ability sync ACK with no matching bridge transaction: {SyncId}", ack.SyncId);
                return;
            }
            if (ack.Status == "success" && ack.AppliedSeatCount == expected.ExpectedSeatCount)
            {
                _confirmedAbilityRuntimeIdentity = new AbilityRuntimeProtocol.AbilityRuntimeEnvelope(
                    "start",
                    ack.MatchId,
                    ack.Revision,
                    ack.ContentDigest,
                    Math.Max(1, _matchRuntimeBridge?.Snapshot.RuntimeEpoch ?? 1),
                    $"round-{Math.Max(1, _currentRound)}");
            }
            _ = PostAbilitySyncFinalAckAsync(ack);
        }
        catch (AbilitySyncProtocolException ex)
        {
            Logger.LogWarning(ex, "Ignored malformed ability sync ACK from entertainment plugin.");
        }
    }

    private void OnAbilityRuntimeReadyCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (player is not null) return;
        if (AbilityRuntimeProtocol.ShouldDispatchAuthoritativeReady(
                ReadConfirmedAbilityIdentity(),
                _matchRuntimeBridge?.Snapshot,
                _currentMatchController))
        {
            DispatchCaorenAbilityRoundStart(firstRound: true);
        }
    }

    private void ResetEntertainmentAbilitySyncState(string? matchId)
    {
        _pendingAbilitySync.Clear();
        _confirmedAbilityRuntimeIdentity = null;
        try
        {
            if (string.IsNullOrWhiteSpace(matchId))
            {
                Server.ExecuteCommand(AbilitySyncProtocol.ClearCommandName);
                return;
            }
            var reset = AbilitySyncProtocol.BuildResetCommand(matchId);
            Server.ExecuteCommand($"{reset.Name} {reset.Argument}");
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Failed to reset entertainment ability sync state for MatchId={MatchId}", matchId);
        }
    }

    private async Task PostAbilitySyncProgressAsync(AbilitySyncProtocol.AbilitySyncBeginEnvelope begin)
    {
        if (!ShouldProcessPluginContinuation(_isUnloading)) return;
        using var response = await _http.PostAsJsonAsync("api/plugin/ability-sync-progress", new
        {
            syncId = begin.SyncId,
            matchId = begin.MatchId,
            revision = begin.Revision,
            contentDigest = begin.ContentDigest,
        }, _jsonOptions);
        if (!response.IsSuccessStatusCode)
        {
            Logger.LogWarning("Ability sync progress rejected: {Status}", response.StatusCode);
        }
    }

    private async Task PostAbilitySyncFinalAckAsync(AbilitySyncFinalAckEnvelope ack)
    {
        var payload = new
        {
            status = ack.Status,
            syncId = ack.SyncId,
            matchId = ack.MatchId,
            revision = ack.Revision,
            contentDigest = ack.ContentDigest,
            appliedSeatCount = ack.AppliedSeatCount,
            errorCode = ack.ErrorCode,
            errorMessage = ack.ErrorMessage,
        };
        const int maxAttempts = 3;
        var cancellationToken = _outboundCts.Token;
        for (var attempt = 1; attempt <= maxAttempts && ShouldProcessPluginContinuation(_isUnloading); attempt++)
        {
            try
            {
                if (attempt > 1) await Task.Delay(TimeSpan.FromMilliseconds(200 * (attempt - 1)), cancellationToken);
                using var response = await _http.PostAsJsonAsync("api/plugin/ability-sync-ack", payload, _jsonOptions, cancellationToken);
                if (response.IsSuccessStatusCode) return;
                if (attempt == maxAttempts || ((int)response.StatusCode < 500
                    && response.StatusCode != System.Net.HttpStatusCode.RequestTimeout))
                {
                    Logger.LogWarning("Ability sync final ACK rejected: {Status}", response.StatusCode);
                    return;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
            {
                if (attempt == maxAttempts)
                    Logger.LogWarning(error, "Unable to deliver ability sync final ACK for {SyncId}.", ack.SyncId);
            }
        }
    }

    private static double ReadPayloadDouble(JsonElement payload, string propertyName, double fallback)
    {
        if (payload.ValueKind != JsonValueKind.Object ||
            !payload.TryGetProperty(propertyName, out var element) ||
            !element.TryGetDouble(out var value) ||
            !double.IsFinite(value))
        {
            return fallback;
        }

        return Math.Clamp(value, 0.25, 5);
    }

    private static HashSet<string> GetConnectedRealPlayerSteamIds() => Utilities.GetPlayers()
        .Where(IsRealPlayer)
        .Select(candidate => candidate.SteamID.ToString())
        .ToHashSet(StringComparer.Ordinal);

    private static bool IsServerWarmup()
    {
        try
        {
            var rules = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules")
                .FirstOrDefault()?.GameRules;
            return rules?.WarmupPeriod ?? true;
        }
        catch
        {
            return true;
        }
    }
    private void ApplyRuntimeWebCommand(PluginCommand command)
    {
        if (_matchRuntimeBridge?.PendingCleanup == true && command.Payload.ValueKind == JsonValueKind.Object
            && command.Payload.TryGetProperty("action", out var cleanupAction)
            && cleanupAction.ValueKind == JsonValueKind.String && cleanupAction.GetString() == "abort")
        {
            // Cleanup stays reachable even if the web/local enable flag changed after settlement.
            var cleanup = _matchRuntimeBridge.ApplyWebCommand(command.Payload, true, "caoren");
            if (cleanup.Ok) PrintToAllPlayers("[草台杯] 比赛运行时待恢复状态已清理。");
            else Logger.LogWarning("Runtime cleanup retry rejected: {Code}", cleanup.Code);
            return;
        }
        if (!RuntimeOwnsMatch || _matchRuntimeBridge is null || command.Payload.ValueKind != JsonValueKind.Object) return;
        if (!MatchRuntimeOwnership.CanClaim(RuntimeOwnsMatch,CaorenCupCoreAccess.TryGet()?.GameModes.State.Lifecycle,CaorenCupPracticeState.IsPracticeActive)) {
            Logger.LogWarning("Rejecting formal match command due to a match controller conflict.");
            return;
        }
        var action = command.Payload.TryGetProperty("action", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() : "";
        if (action is "load" or "begin_going_live")
        {
            var required = RequiresFormalAbilityRoster || (action == "load"
                && command.Payload.TryGetProperty("modeId", out var mode) && mode.ValueKind == JsonValueKind.String
                && string.Equals(mode.GetString(), "ability", StringComparison.OrdinalIgnoreCase));
            var matchId = command.Payload.TryGetProperty("matchId", out var match) && match.ValueKind == JsonValueKind.String
                ? match.GetString() : null;
            var revision = command.Payload.TryGetProperty("revision", out var rev) && rev.ValueKind == JsonValueKind.Number
                && rev.TryGetInt32(out var value) ? value : 0;
            if (!FormalAbilityGateOpen(required, matchId, revision))
            {
                Logger.LogWarning("Rejected match action: ABILITY_SYNC_BLOCKED ({Action})", action);
                return;
            }
        }
        if (IsPracticeBlockingMatchAction(_practiceRuntime?.Stage ?? PracticeStage.Inactive, action)) return;
        if (action == "set_ready_from_web") RefreshRuntimeRosterPlayers();
        var result=_matchRuntimeBridge.ApplyWebCommand(command.Payload,true,_currentMatchController);
        if (!result.Ok)
        {
            Logger.LogWarning("Rejected match action: {Code}", result.Code);
            return;
        }
        if (result.Code == "RESTORE_REQUESTED")
            CaorenCupChat.PrintToChatAll(result.Message);
        else if (result.Code == "UNPAUSED")
            PrintToAllPlayers("已请求恢复比赛。");
        else if (action is "load" or "begin_warmup" or "begin_ready_check" or "begin_going_live" or "force_pause" or "restore" or "abort" or "substitute")
            PrintToAllPlayers($"[草台杯] 比赛运行时操作已生效：{action}。");
        if (action == "load")
        {
            StartFormalBindingAdmission(_matchRuntimeBridge.Snapshot.MatchId);
            StopDemoRecording();
            _bridgeStatsCheckpoints.Clear();
            ApplyRuntimeRosterAssignments(command.Payload);
        }
        if (action is "begin_warmup" or "begin_ready_check" or "begin_going_live" or "force_pause"
            or "force_unpause" or "restore" or "abort" or "substitute" or "confirm_side_swap")
            RequestMatchStateHeartbeat();
        if (action == "set_ready_from_web")
        {
            var steamId = command.Payload.GetProperty("steamId").GetString();
            var target = Utilities.GetPlayers().FirstOrDefault(player =>
                IsRealPlayer(player) && player.SteamID.ToString() == steamId);
            if (target is not null)
                ReplyToPlayer(target, result.Code == "AWAITING_ARRIVAL"
                    ? "已收到准备确认，请加入指定队伍。" : "已确认准备。");
            TryStartReadyMatch();
            RequestMatchStateHeartbeat();
        }
        if (action is "confirm_side_swap" or "substitute" or "add_pregame_seat")
        {
            SyncRuntimeRosterAssignmentsFromAdapter();
            EnforceTeamAssignments();
            RequestMatchStateHeartbeat();
        }
        if (action=="substitute") DispatchAbilitySubstitution(new Dictionary<string,object?> {
            ["seatId"]=command.Payload.TryGetProperty("seatId",out var seat)?seat.GetString():null,
            ["steamId"]=command.Payload.TryGetProperty("steamId",out var steam)?steam.GetString():null });
        if (action == "abort")
        {
            ClearTeamAssignments();
            FinishFormalBindingAdmission();
            DispatchCaorenAbilityStop("aborted");
        }
        DispatchPendingAbilityRestore();
    }

    internal void StopPracticeOnMapEnd()
    {
        _practiceRuntime?.Stop();
        ReleasePracticeAuthorityIfIdle();
    }

    private void CleanupAuthority(string reason)
    {
        StopPracticeOnMapEnd();
        _matchRuntimeBridge?.Cleanup(reason);
    }

    private bool ObserveAuthoritativeRoundStart()
    {
        if (_matchRuntimeBridge?.RequiresAuthority != true) return false;
        if (!RuntimeOwnsMatch || _matchRuntimeBridge.PendingCleanup) return true;
        var first=_matchRuntimeBridge.Snapshot.Stage==MatchStage.GoingLive;
        var warmup = IsServerWarmup();
        if (first && !warmup) ResetLiveMatchStats(0);
        var rules = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules").FirstOrDefault()?.GameRules;
        var result = _matchRuntimeBridge.OnNativeRoundStart(warmup,
            JsonSerializer.SerializeToElement(BuildLivePlayers(), _jsonOptions), rules?.TotalRoundsPlayed + 1);
        if (result.Code is "RESTORE_FAILED" or "RESTORE_TIMEOUT")
        {
            CaorenCupChat.PrintToChatAll("回合恢复未完成，比赛保持技术暂停，请管理员重新恢复回合。");
            RequestMatchStateHeartbeat();
            return true;
        }
        if (result.Ok) {
            if (result.Code == "ROUND_RESTORED")
            {
                SyncRuntimeRosterAssignmentsFromAdapter();
                DispatchPendingAbilityRestore();
                CaorenCupChat.PrintToChatAll($"已恢复第 {_matchRuntimeBridge.Snapshot.CompletedRounds + 1} 回合，等待管理员继续。");
                RequestMatchStateHeartbeat();
            }
            _currentRound=_matchRuntimeBridge.Snapshot.CompletedRounds+1;
            CaptureBridgeStatsCheckpoint(); DispatchCaorenAbilityRoundStart(first);
            RefreshRoundHealthState(); EnforceTeamAssignments();
        }
        return true; // Staging/warmup cannot leak a native round as a formal round.
    }

    private bool ObserveAuthoritativeRoundEnd(string? winner)
    {
        if (_matchRuntimeBridge?.RequiresAuthority != true) return false;
        if (!RuntimeOwnsMatch || _matchRuntimeBridge.PendingCleanup) return true;
        if (winner is not ("CT" or "T")) return true;
        var result=_matchRuntimeBridge.OnNativeRoundEnd(winner=="CT"?EngineSide.CounterTerrorist:EngineSide.Terrorist,
            JsonSerializer.SerializeToElement(BuildLivePlayers(), _jsonOptions));
        if (!result.Ok) return true;
        _scoreCt=_matchRuntimeBridge.Snapshot.TeamAEngineSide==EngineSide.CounterTerrorist?_matchRuntimeBridge.Snapshot.ScoreA:_matchRuntimeBridge.Snapshot.ScoreB;
        _scoreT=_matchRuntimeBridge.Snapshot.TeamAEngineSide==EngineSide.Terrorist?_matchRuntimeBridge.Snapshot.ScoreA:_matchRuntimeBridge.Snapshot.ScoreB;
        QueueSnapshot();
        if (result.MatchFinished) DispatchCaorenAbilityStop("completed");
        return true;
    }
    private void RecoverRuntime(PluginHeartbeatResponse? state)
    {
        if (!RuntimeOwnsMatch || _matchRuntimeBridge is null || _matchRuntimeBridge.RequiresAuthority
            || state?.MatchRuntime is not { Stage: not MatchStage.Disabled and not MatchStage.Completed and not MatchStage.Aborted } snapshot
            || state.MatchRuntimeDefinition.ValueKind != JsonValueKind.Object) return;
        if (!MatchRuntimeOwnership.CanClaim(RuntimeOwnsMatch,CaorenCupCoreAccess.TryGet()?.GameModes.State.Lifecycle,
            CaorenCupPracticeState.IsPracticeActive)) return;
        if (_practiceRuntime?.RequiresAuthority == true) return;
        var result = _matchRuntimeBridge.RecoverFromWeb(state.MatchRuntimeDefinition, snapshot, state.MatchRestorePoints);
        if (!result.Ok) return;
        StartFormalBindingAdmission(_matchRuntimeBridge.Snapshot.MatchId);
        SyncRuntimeRosterAssignmentsFromAdapter();DispatchPendingAbilityRestore();
    }
}
