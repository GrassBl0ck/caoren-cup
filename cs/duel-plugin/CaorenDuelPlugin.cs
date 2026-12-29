using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;
using static CaorenDuel.DuelPluginUtils;
using CaorenCup.Contracts;

namespace CaorenDuel;

[MinimumApiVersion(374)]
public sealed class CaorenDuelPlugin : BasePlugin
{
    public override string ModuleName => "Caotai Cup Duel";
    public override string ModuleVersion => "2.10.0";
    public override string ModuleAuthor => "Caotai Cup";
    public override string ModuleDescription => "Standalone game-managed duel mode for the Caotai Cup community servers.";

    private readonly DuelGameSession _duelSession = new();
    private DuelGameModeProvider _gameModeProvider = null!;
    private GameModeRuntimeContext? _modeContext;
    private string? _activationMap;
    private bool _warmupRequested;
    private readonly DuelServerCvarScope _duelServerCvars = new();
    private readonly DuelCleanupState _duelCleanupState = new();
    private readonly List<CounterStrikeSharp.API.Modules.Timers.Timer> _timers = new();
    private CounterStrikeSharp.API.Modules.Timers.Timer? _duelSafetyTimer;
    private volatile bool _isUnloading;
    private readonly Dictionary<string, CsTeam> _teamAssignments = new(StringComparer.Ordinal);
    private readonly HashSet<string> _teamAssignmentBypass = new(StringComparer.Ordinal);
    private bool _teamLockEnabled;
    private bool _duelModeEnabled;
    private int _duelPistolRounds = 8;
    private int _duelRifleRounds = 16;
    private int _duelSniperRounds = 12;
    private string _duelUtilityMode = "none";
    private int _duelFormalRound;
    private DuelStage? _duelLastAnnouncedStage;
    private float _duelRoundProtectionEndsAt;
    private readonly Dictionary<string, float> _duelProtectionNoticeAt = new(StringComparer.Ordinal);
    private readonly Random _duelRandom = new();
    private readonly Dictionary<string, string> _duelPendingPrimary = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _duelPendingSecondary = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _duelCurrentPrimary = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _duelCurrentSecondary = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PendingAwpRequest> _duelAwpRequests = new(StringComparer.Ordinal);
    private int _duelLoadoutGeneration;
    private int _duelRoundSequence;
    private bool _gameManagedDuelRuntimeActive;
    private bool _duelCvarRestorePending;
    private static Action<Action> MapStartLifecycleSchedule => Server.NextWorldUpdate;
    private static readonly DuelWorkshopMap[] DuelWorkshopMaps =
    [
        new("5e_akm4_aim_duel", "3250543760"),
        new("AIM Map", "3084291314"),
        new("aim_awp [CS2 Port]", "3444237717"),
        new("The_Arena", "3529094738"),
        new("5e_awp_space", "3250550000"),
        new("AIM TRAINING DUEL", "3714852830"),
        new("AimDuel", "3581460570"),
    ];
    private static readonly Dictionary<string, string> DuelWeaponAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["usp"] = "weapon_usp_silencer",
        ["glock"] = "weapon_glock",
        ["p2k"] = "weapon_hkp2000",
        ["elite"] = "weapon_elite",
        ["fn57"] = "weapon_fiveseven",
        ["cz75"] = "weapon_cz75a",
        ["r8"] = "weapon_revolver",
        ["tec9"] = "weapon_tec9",
        ["deagle"] = "weapon_deagle",
        ["p250"] = "weapon_p250",
        ["ak"] = "weapon_ak47",
        ["a1"] = "weapon_m4a1_silencer",
        ["a4"] = "weapon_m4a1",
        ["famas"] = "weapon_famas",
        ["galil"] = "weapon_galilar",
        ["aug"] = "weapon_aug",
        ["553"] = "weapon_sg556",
        ["ssg"] = "weapon_ssg08",
        ["awp"] = "weapon_awp",
        ["mac10"] = "weapon_mac10",
        ["mp9"] = "weapon_mp9",
        ["p90"] = "weapon_p90",
        ["mp7"] = "weapon_mp7",
        ["ump"] = "weapon_ump45",
        ["bizon"] = "weapon_bizon",
        ["negev"] = "weapon_negev",
        ["mp5"] = "weapon_mp5sd",
    };
    private static readonly HashSet<string> DuelPistolAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        "usp", "glock", "p2k", "elite", "fn57", "cz75", "r8", "tec9", "deagle", "p250"
    };
    private static readonly HashSet<string> DuelRifleAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        "ak", "a1", "a4", "famas", "galil", "aug", "553", "ssg", "awp",
        "mac10", "mp9", "p90", "mp7", "ump", "bizon", "negev", "mp5"
    };

    public override void Load(bool hotReload)
    {
        _isUnloading = false;
        AddCommand("css_guns", "查看单挑模式可切换枪械。用法：/guns", OnDuelGunsCommand);
        AddCommand("css_agree_awp", "同意对方在步枪阶段使用 AWP。用法：/agree_awp", OnDuelAgreeAwpCommand);
        RegisterDuelWeaponCommands();
        _gameModeProvider = new(ValidateDuelRoster, StartDuelWarmup, StartGameManagedDuel, StopGameManagedDuel, OnDuelAdminCommand);
        CaorenCupGameModeRegistry.Register(_gameModeProvider);
        // This listener receives damage even when another mode owns the match.
        new WarmupPlan([], typeof(CaorenDuelPlugin))
            .LimitTo(typeof(CaorenDuelPlugin), nameof(OnPlayerTakeDamagePre)).PrepareImmediately();
        RegisterListener<Listeners.OnPlayerTakeDamagePre>(OnPlayerTakeDamagePre);
        RegisterListener<Listeners.OnMapStart>(OnMapStart);
        AddCommandListener("jointeam", OnJoinTeamCommand, HookMode.Pre);
        AddCommandListener("drop", OnDuelDropCommand, HookMode.Pre);
        StartDuelSafetyTimer();
        Logger.LogInformation("{Name} loaded.", ModuleName);
    }

    public override void Unload(bool hotReload)
    {
        _isUnloading = true;
        CaorenCupGameModeRegistry.Unregister(_gameModeProvider);
        CleanupDuelImmediately();
        _modeContext?.RequestStop?.Invoke();
        StopTimers();
        RemoveCommandListener("jointeam", OnJoinTeamCommand, HookMode.Pre);
        RemoveCommandListener("drop", OnDuelDropCommand, HookMode.Pre);
    }

    private void StopTimers()
    {
        foreach (var timer in _timers.ToArray())
        {
            try
            {
                timer.Kill();
            }
            catch (Exception ex)
            {
                Logger.LogDebug(ex, "Failed to stop CaorenDuel plugin timer");
            }
        }

        _timers.Clear();
        _duelSafetyTimer = null;
    }

    private void StartDuelSafetyTimer()
    {
        if (_duelSafetyTimer != null)
        {
            _timers.Remove(_duelSafetyTimer);
            try
            {
                _duelSafetyTimer.Kill();
            }
            catch (Exception ex)
            {
                Logger.LogDebug(ex, "Failed to replace duel safety timer");
            }
        }

        _duelSafetyTimer = AddTimer(1.0f, () =>
        {
            if (_isUnloading) return;
            RetryPendingGameManagedDuelCvarsAtSafePoint();
            EnforceTeamAssignments();
        }, TimerFlags.REPEAT | TimerFlags.STOP_ON_MAPCHANGE);
        _timers.Add(_duelSafetyTimer);
    }

    private void RegisterDuelWeaponCommands()
    {
        foreach (var alias in DuelWeaponAliases.Keys)
        {
            AddCommand("css_" + alias, $"单挑模式切换枪械：/{alias}", OnDuelWeaponCommand);
        }
    }

    private DuelStage? SelectionStage() =>
        DuelRuntimePolicy.SelectionStage(_duelSession.Config, _duelFormalRound);

    private void OnDuelGunsCommand(CCSPlayerController? player, CommandInfo command)
    {
        if (!_duelModeEnabled || !IsRealPlayer(player))
        {
            ReplyToPlayer(player, "[草台杯] 当前没有启用单挑枪械规则。");
            return;
        }

        var stage = SelectionStage();
        if (stage is null)
        {
            ReplyToPlayer(player, "[草台杯] 已是最后一回合，无法预约换枪。");
            return;
        }
        if (stage == DuelStage.Pistol)
        {
            ReplyToPlayer(player, "[草台杯] 手枪阶段可切换：/usp /glock /p2k /elite /fn57 /cz75 /r8 /tec9 /deagle /p250");
        }
        else if (stage == DuelStage.Rifle)
        {
            ReplyToPlayer(player, "[草台杯] 步枪阶段可切换：/ak /a1 /a4 /famas /galil /aug /553 /ssg /awp");
            ReplyToPlayer(player, "[草台杯] 也可切换：/mac10 /mp9 /p90 /mp7 /ump /bizon /negev /mp5");
            ReplyToPlayer(player, "[草台杯] 副武器可切换：/usp /glock /p2k /elite /fn57 /cz75 /r8 /tec9 /deagle /p250");
        }
        else
        {
            ReplyToPlayer(player, "[草台杯] 下回合为狙击阶段，可切换：/ssg /awp");
        }
    }

    private void OnDuelWeaponCommand(CCSPlayerController? player, CommandInfo command)
    {
        if (!_duelModeEnabled || !IsRealPlayer(player)) return;
        var alias = command.GetCommandString.TrimStart('!', '/').Replace("css_", "", StringComparison.OrdinalIgnoreCase).ToLowerInvariant();
        if (!DuelWeaponAliases.TryGetValue(alias, out var weapon)) return;
        RequestDuelWeapon(player!, alias, weapon);
    }

    private void OnDuelAgreeAwpCommand(CCSPlayerController? player, CommandInfo command)
    {
        if (!_duelModeEnabled || !IsRealPlayer(player)) return;
        var steamId = player!.SteamID.ToString();
        var myTeam = player.Team;
        var request = _duelAwpRequests.Values.FirstOrDefault(r => r.RequesterTeam != myTeam && r.RequiredApprovals.Contains(steamId));
        if (request == null)
        {
            ReplyToPlayer(player, "[草台杯] 当前没有需要你确认的 AWP 申请。");
            return;
        }

        if (!request.Approvals.Add(steamId))
        {
            ReplyToPlayer(player, "[草台杯] 你已同意这次 AWP 申请，无需重复确认。");
            return;
        }
        ReplyToPlayer(player, "[草台杯] 已同意对方下回合使用 AWP。");
        var missing = request.RequiredApprovals.Where(id => !request.Approvals.Contains(id)).ToList();
        if (missing.Count > 0)
        {
            PrintToAllPlayers($"AWP 申请还需 {missing.Count} 名对方玩家同意。");
            return;
        }

        DuelRuntimePolicy.QueuePrimary(_duelPendingPrimary, _duelAwpRequests, request.RequesterSteamId, "weapon_awp");
        PrintToAllPlayers("AWP 申请已通过，下回合生效。");
    }

    private void OnDuelAdminCommand(IReadOnlyList<string> args, ActiveGameModeState state, Action<string> reply)
    {
        var isSelected = state.ModeId == _gameModeProvider.Descriptor.Id;
        var parsed = DuelAdminCommandParser.Parse(args);
        if (parsed.Kind is not (DuelAdminCommandKind.Invalid or DuelAdminCommandKind.Help
            or DuelAdminCommandKind.Maps or DuelAdminCommandKind.Status))
        {
            if (!isSelected) { reply("请先用 /gm duel 选择单挑模式。"); return; }
            if (state.Lifecycle is GameModeLifecycleState.Warmup or GameModeLifecycleState.Stopping ||
                CaorenCupMatchAuthority.IsOwnedOutsideCore || CaorenCupPracticeState.IsPracticeActive)
            {
                reply("模式正在热身、清理或由其他玩法控制，暂不能执行此操作。");
                return;
            }
        }
        switch (parsed.Kind)
        {
            case DuelAdminCommandKind.Help:
                ShowDuelAdminHelp(reply);
                break;
            case DuelAdminCommandKind.Status:
                ShowDuelStatus(reply, isSelected ? state.Lifecycle : null);
                break;
            case DuelAdminCommandKind.Rounds:
                var rounds = parsed.Rounds!.Value;
                ApplyDuelAdminConfig(reply, _duelSession.Config with
                {
                    PistolRounds = rounds.Pistol,
                    RifleRounds = rounds.Rifle,
                    SniperRounds = rounds.Sniper
                });
                break;
            case DuelAdminCommandKind.Time:
                ApplyDuelAdminConfig(reply, _duelSession.Config with
                {
                    RoundTimeMinutes = parsed.RoundTimeMinutes!.Value
                });
                break;
            case DuelAdminCommandKind.Nades:
                ApplyDuelAdminConfig(reply, _duelSession.Config with
                {
                    UtilityMode = parsed.Value ?? string.Empty
                });
                break;
            case DuelAdminCommandKind.Reset:
                ApplyDuelAdminConfig(reply, new DuelGameConfig());
                break;
            case DuelAdminCommandKind.Pause:
                PauseGameManagedDuel(reply);
                break;
            case DuelAdminCommandKind.Resume:
                ResumeGameManagedDuel(reply);
                break;
            case DuelAdminCommandKind.Maps:
                ShowDuelMapHelp(reply);
                break;
            case DuelAdminCommandKind.Map:
                SwitchDuelMap(reply, parsed.Value ?? string.Empty);
                break;
            default:
                reply(parsed.Error ?? "未知子命令，请使用 /duel。");
                break;
        }
    }

    private static void ShowDuelAdminHelp(Action<string> reply)
    {
        foreach (var line in BuildDuelAdminHelpLines()) reply(line);
    }
    private static IReadOnlyCollection<string> BuildDuelAdminHelpLines() =>
    [
        "先用 /gm duel 选择模式，按需用 /duel map 换图；等待玩家重连并选好 T/CT。",
        "再按需配置，最后用 /duel start 或 /gm start 开始热身。换图、改回合或人数不足时无需重选。",
        "单挑仅由游戏内管理；/gm stop 终止本局。",
        "/duel status：查看单挑比分、阶段和配置。",
        "/duel rounds <手枪> <步枪> <狙击>：设置各阶段回合数，总和至少 1。",
        "/duel time <分钟>：设置每回合 0.25～5 分钟。",
        "/duel nades <none|random1|random2|random3|full>",
        "道具：none 无道具，random1/2/3 随机发 1/2/3 件，full 全道具。",
        "/duel reset：恢复默认配置。",
        "/duel pause；/duel resume：暂停或恢复比赛。",
        "/duel maps；/duel map <序号|地图名|创意工坊ID>：查看或切换地图。",
        "/guns：查看可切换枪械；/agree_awp：同意对方在步枪阶段用 AWP。"
    ];
    private static DuelParticipant[] ReadDuelParticipants() => Utilities.GetPlayers()
        .Where(IsRealPlayer)
        .Where(candidate => candidate.Team is CsTeam.Terrorist or CsTeam.CounterTerrorist)
        .Select(candidate => new DuelParticipant(candidate.SteamID.ToString(), SafePlayerName(candidate),
            candidate.Team == CsTeam.Terrorist ? DuelTeam.Terrorist : DuelTeam.CounterTerrorist))
        .ToArray();

    private GameModeResult ValidateDuelRoster()
    {
        if (_isUnloading || IsDuelStartBlocked(_duelCleanupState.RestartPending, !_duelCvarRestorePending))
            return GameModeResult.Fail("单挑插件正在卸载或上一局仍在清理，请稍后重试。");
        return _duelSession.CanStart(ReadDuelParticipants(), out var error)
            ? GameModeResult.Ok("单挑参赛者校验通过。") : GameModeResult.Fail($"无法开始单挑：{error}");
    }

    private GameModeResult StartDuelWarmup(GameModeRuntimeContext context)
    {
        _modeContext = context;
        _activationMap = context.GetCurrentMap();
        // Core already applied the on-disk preset. Keep the embedded settings only
        // as defaults for older hosts and retain the requested countdown.
        var plan = DuelRuntimePolicy.BuildWarmupCvarPlan(context.WarmupSeconds);
        _duelServerCvars.Apply(plan.Where(setting => setting.Name == "mp_warmuptime"
            || context.ModePreset?.ContainsKey(setting.Name) != true));
        _warmupRequested = true;
        Server.ExecuteCommand("mp_warmup_start");
        return GameModeResult.Ok("单挑进入热身。");
    }

    private GameModeResult StartGameManagedDuel(GameModeRuntimeContext context)
    {
        if (_isUnloading || CaorenCupPracticeState.IsPracticeActive ||
            !string.Equals(_activationMap, context.GetCurrentMap(), StringComparison.OrdinalIgnoreCase))
            return GameModeResult.Fail("单挑启动条件已变化，请在当前地图重新开始。");

        var participants = ReadDuelParticipants();
        if (!_duelSession.TryStart(participants, out var error))
            return GameModeResult.Fail($"无法开始单挑：{error}");
        _gameManagedDuelRuntimeActive = true;
        _duelCvarRestorePending = false;
        try
        {
            var config = _duelSession.Config;
            _teamAssignments.Clear();
            foreach (var participant in participants)
            {
                _teamAssignments[participant.SteamId] = participant.Team == DuelTeam.Terrorist
                    ? CsTeam.Terrorist
                    : CsTeam.CounterTerrorist;
            }

            _teamAssignmentBypass.Clear();
            _teamLockEnabled = true;

            ActivateDuelRuntime(config);
            _warmupRequested = false;

            var tNames = string.Join("、", participants
                .Where(item => item.Team == DuelTeam.Terrorist)
                .Select(item => item.Name));
            var ctNames = string.Join("、", participants
                .Where(item => item.Team == DuelTeam.CounterTerrorist)
                .Select(item => item.Name));
            PrintToAllPlayers(FormatDuelConfig(config));
            PrintToAllPlayers($"T 参赛者：{tNames}");
            PrintToAllPlayers($"CT 参赛者：{ctNames}");
            Logger.LogInformation(
                "Started game-managed duel session with {TCount} T and {CtCount} CT participants.",
                participants.Count(item => item.Team == DuelTeam.Terrorist),
                participants.Count(item => item.Team == DuelTeam.CounterTerrorist));
            return GameModeResult.Ok("单挑参赛队伍已锁定。");
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to start game-managed duel; restoring server state.");
            CleanupDuelImmediately();
            return GameModeResult.Fail($"单挑开赛失败：{ex.Message}");
        }
    }
    private void ShowDuelStatus(Action<string> reply, GameModeLifecycleState? modeState)
    {
        var status = _duelSession.ControlMode == DuelControlMode.GameManaged
            ? $"游戏内管理 / {DuelLifecycleLabel(_duelSession.Lifecycle)}"
            : modeState switch
            {
                GameModeLifecycleState.Lobby => "待开赛，双方选好 T/CT 后用 /duel start 开始",
                GameModeLifecycleState.Warmup => "热身中",
                _ => modeState?.ToString() ?? "未选择"
            };
        var completedRounds = _duelSession.CompletedRounds;
        var scoreT = _duelSession.ScoreT;
        var scoreCt = _duelSession.ScoreCt;

        reply($"单挑状态：{status}；已完成 {completedRounds} 回合；比分 T {scoreT} : {scoreCt} CT。");
        reply($"{FormatDuelConfig(_duelSession.Config)}");
        if (_duelSession.ControlMode == DuelControlMode.GameManaged)
        {
            foreach (var line in BuildGameManagedDuelStatusLines(_duelSession))
            {
                reply(line);
            }
        }
        if (_duelSession.ControlMode == DuelControlMode.GameManaged && !string.IsNullOrWhiteSpace(_duelSession.PauseReason))
        {
            reply($"暂停原因：{_duelSession.PauseReason}");
        }
    }

    private static IReadOnlyCollection<string> BuildGameManagedDuelStatusLines(DuelGameSession session)
    {
        var tNames = session.Participants.Values
            .Where(participant => participant.Team == DuelTeam.Terrorist)
            .Select(participant => participant.Name)
            .ToArray();
        var ctNames = session.Participants.Values
            .Where(participant => participant.Team == DuelTeam.CounterTerrorist)
            .Select(participant => participant.Name)
            .ToArray();
        var stage = session.CurrentStage switch
        {
            DuelGameStage.Pistol => "手枪",
            DuelGameStage.Rifle => "步枪",
            DuelGameStage.Sniper => "狙击枪",
            _ => session.CurrentStage.ToString()
        };
        var remainingRounds = Math.Max(0, session.Config.TotalRounds - session.CompletedRounds);
        return
        [
            $"[草台杯] 当前阶段：{stage}；剩余 {remainingRounds} 回合。",
            $"[草台杯] T 参赛者（{tNames.Length}）：{string.Join("、", tNames)}",
            $"[草台杯] CT 参赛者（{ctNames.Length}）：{string.Join("、", ctNames)}"
        ];
    }

    private static string DuelLifecycleLabel(DuelLifecycle lifecycle)
    {
        return lifecycle switch
        {
            DuelLifecycle.Running => "进行中",
            DuelLifecycle.Paused => "已暂停",
            DuelLifecycle.Finished => "已结束",
            _ => "未开始"
        };
    }

    private void ApplyDuelAdminConfig(Action<string> reply, DuelGameConfig config)
    {
        if (!_duelSession.TryUpdateConfig(config, out var error))
        {
            reply($"配置未修改：{error}");
            return;
        }

        PrintToAllPlayers($"单挑配置已更新：{FormatDuelConfig(_duelSession.Config)}");
    }

    private void PauseGameManagedDuel(Action<string> reply)
    {
        if (_duelSession.ControlMode != DuelControlMode.GameManaged || _duelSession.Lifecycle != DuelLifecycle.Running)
        {
            reply("当前没有正在进行的游戏内单挑可暂停。");
            return;
        }

        PauseGameManagedDuel("已请求手动暂停");
        Logger.LogInformation("Game-managed duel paused by an administrator.");
    }

    private void PauseGameManagedDuel(string reason)
    {
        _duelSession.Pause(reason);
        Server.ExecuteCommand("mp_pause_match");
        PrintToAllPlayers($"游戏内单挑已暂停：{reason}。");
    }

    private void ResumeGameManagedDuel(Action<string> reply)
    {
        EvaluateGameManagedConnectivity();
        if (!_duelSession.TryResume(out var error))
        {
            reply($"无法恢复单挑：{error}");
            return;
        }

        Server.ExecuteCommand("mp_unpause_match");
        Logger.LogInformation("Game-managed duel resumed by an administrator.");
        PrintToAllPlayers("游戏内单挑已请求恢复。");
    }

    private void EvaluateGameManagedConnectivity()
    {
        if (_duelSession.ControlMode != DuelControlMode.GameManaged) return;
        _duelSession.UpdateConnectedPlayers(GetConnectedRealPlayerSteamIds());
    }

    private static HashSet<string> GetConnectedRealPlayerSteamIds() => Utilities.GetPlayers()
        .Where(IsRealPlayer)
        .Select(candidate => candidate.SteamID.ToString())
        .ToHashSet(StringComparer.Ordinal);

    private GameModeResult StopGameManagedDuel()
    {
        if (_gameManagedDuelRuntimeActive)
            AbortGameManagedDuel("本次不计算胜负");
        if (_duelCleanupState.RestartPending)
            return GameModeResult.Ok("单挑正在收尾，等待清理回合。") with { Pending = true };

        CleanupDuelImmediately();
        if (_duelCvarRestorePending)
            return GameModeResult.Fail("单挑服务器参数仍在恢复中。");

        _modeContext = null;
        _activationMap = null;
        return GameModeResult.Ok("单挑设置已恢复。");
    }
    private void SwitchDuelMap(Action<string> reply, string input)
    {
        var hasPendingCvarRestore = _duelCvarRestorePending;
        if (IsDuelMapChangeBlocked(
            _duelSession.ControlMode,
            _duelSession.Lifecycle,
            hasPendingCvarRestore,
            _duelCleanupState.RestartPending))
        {
            var message = _duelCleanupState.RestartPending
                ? "[草台杯] 上一局清理重启尚未完成，暂时不能切换地图，请稍后重试。"
                : hasPendingCvarRestore
                    ? "[草台杯] 上一次比赛的服务器参数仍在恢复中，暂时不能切换地图，请稍后重试。"
                    : "[草台杯] 游戏内单挑期间不能切换地图，请先终止本局。";
            reply(message);
            return;
        }

        if (string.IsNullOrWhiteSpace(input))
        {
            ShowDuelMapHelp(reply);
            return;
        }

        var map = ResolveDuelWorkshopMap(input);
        if (map == null)
        {
            reply($"没找到单挑地图：{input}");
            ShowDuelMapHelp(reply);
            return;
        }

        Server.ExecuteCommand($"host_workshop_map {map.WorkshopId}");
        Logger.LogInformation("Switching directly to duel workshop map {Map} ({WorkshopId}).", map.Name, map.WorkshopId);
        PrintToAllPlayers($"已请求切换单挑地图：{map.Name} ({map.WorkshopId})。");
    }

    private static bool IsDuelStartBlocked(
        bool cleanupRestartPending,
        bool cvarRestoreReady) =>
        cleanupRestartPending || !cvarRestoreReady;

    private static bool ShouldRetryPendingDuelCvars(
        bool hasActiveRuntime,
        bool restorePending) =>
        !hasActiveRuntime && restorePending;

    private static bool IsDuelMapChangeBlocked(
        DuelControlMode controlMode,
        DuelLifecycle lifecycle,
        bool hasPendingCvarRestore,
        bool cleanupRestartPending) =>
        cleanupRestartPending ||
        hasPendingCvarRestore ||
        (controlMode == DuelControlMode.GameManaged &&
            lifecycle is DuelLifecycle.Running or DuelLifecycle.Paused);

    private static string FormatDuelConfig(DuelGameConfig config)
    {
        var utility = config.UtilityMode switch
        {
            "none" => "无道具",
            "random1" => "随机 1 个道具",
            "random2" => "随机 2 个道具",
            "random3" => "随机 3 个道具",
            "full" => "全道具",
            _ => config.UtilityMode
        };
        return $"配置：手枪 {config.PistolRounds} 回合，步枪 {config.RifleRounds} 回合，狙击枪 {config.SniperRounds} 回合，每回合 {config.RoundTimeMinutes:0.##} 分钟，道具 {utility}。";
    }

    [GameEventHandler]
    public HookResult OnRoundStart(EventRoundStart @event, GameEventInfo info)
    {
        if (_duelCleanupState.TryConsumeRestartRound(out var cleanupMode))
        {
            CompleteDuelCleanupAfterRestart(cleanupMode);
            return HookResult.Continue;
        }

        _duelRoundSequence++;
        if (_duelSession.ControlMode == DuelControlMode.GameManaged &&
            _duelSession.Lifecycle == DuelLifecycle.Running)
        {
            _duelSession.MarkRoundStarted();
        }
        if (_duelModeEnabled) _duelFormalRound = Math.Max(1, _duelSession.ScoreCt + _duelSession.ScoreT + 1);
        if (_duelModeEnabled && SelectionStage() != DuelStage.Rifle)
            _duelAwpRequests.Clear();
        StartDuelRoundProtection();
        if (_duelModeEnabled)
        {
            var players = Utilities.GetPlayers();
            EnforceTeamAssignments(players);
            ApplyDuelLoadoutsForRound(players);
        }
        else
        {
            EnforceTeamAssignments();
        }
        AnnounceDuelRound();
        return HookResult.Continue;
    }

    [GameEventHandler]
    public HookResult OnRoundEnd(EventRoundEnd @event, GameEventInfo info)
    {
        _duelLoadoutGeneration++;
        if (_duelSession.ControlMode != DuelControlMode.GameManaged) return HookResult.Continue;

        var winner = TeamName(@event.Winner);
        if (winner is not ("T" or "CT")) return HookResult.Continue;

        var duelResult = _duelSession.RecordRoundEnd(
            winner == "T" ? DuelTeam.Terrorist : DuelTeam.CounterTerrorist);
        if (duelResult.Finished)
        {
            FinishGameManagedDuel(duelResult);
        }
        return HookResult.Continue;
    }

    private HookResult OnPlayerTakeDamagePre(CCSPlayerPawn victimPawn, CTakeDamageInfo damageInfo)
    {
        if (!_duelModeEnabled || !IsDuelRoundProtectionActive()) return HookResult.Continue;
        if (victimPawn == null || !victimPawn.IsValid) return HookResult.Continue;

        var victim = victimPawn.Controller.Value as CCSPlayerController;
        var attackerPawn = damageInfo.Attacker.Value?.As<CCSPlayerPawn>();
        var attacker = attackerPawn?.Controller.Value as CCSPlayerController;
        if (!IsRealPlayer(victim) || !IsRealPlayer(attacker) || victim == attacker) return HookResult.Continue;
        if (!IsEnemySideKill(TeamName(attacker!.TeamNum), TeamName(victim!.TeamNum))) return HookResult.Continue;

        damageInfo.Damage = 0;
        ShowDuelProtectionHitNotice(attacker);
        return HookResult.Continue;
    }

    private void FinishGameManagedDuel(DuelRoundResult result)
    {
        CaorenCup.Contracts.MatchJournal.Finish("duel");
        var outcome = result.ScoreT > result.ScoreCt
            ? "T 获胜"
            : result.ScoreCt > result.ScoreT
                ? "CT 获胜"
                : "双方战平";
        try
        {
            PrintToAllPlayers($"独立单挑结束：T {result.ScoreT} : {result.ScoreCt} CT，{outcome}。");
            Logger.LogInformation(
                "Game-managed duel finished normally. ScoreT={ScoreT} ScoreCt={ScoreCt}",
                result.ScoreT,
                result.ScoreCt);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Failed to broadcast the game-managed duel result.");
        }
        finally
        {
            BeginDuelCleanup(DuelControlMode.GameManaged, waitForEngineRestart: true);
            _modeContext?.RequestStop?.Invoke();
        }
    }

    private void AbortGameManagedDuel(string reason, bool immediateRestore = false)
    {
        try
        {
            PrintToAllPlayers($"独立单挑已终止：{reason}。");
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Failed to broadcast game-managed duel termination reason: {Reason}", reason);
        }
        finally
        {
            if (immediateRestore) CleanupDuelImmediately(DuelControlMode.GameManaged);
            else BeginDuelCleanup(DuelControlMode.GameManaged);
        }
    }

    private void BeginDuelCleanup(DuelControlMode mode, bool waitForEngineRestart = false)
    {
        if (_duelCleanupState.RestartPending) return;
        _duelCleanupState.Begin(mode);
        _gameManagedDuelRuntimeActive = false;
        _duelModeEnabled = false;
        _teamLockEnabled = false;
        _teamAssignments.Clear();
        _teamAssignmentBypass.Clear();
        _duelCvarRestorePending = _duelServerCvars.PendingRestoreCount > 0;

        if (mode == DuelControlMode.GameManaged)
        {
            TryUnpauseDuelDuringCleanup();
        }

        if (waitForEngineRestart) return;

        try
        {
            Server.ExecuteCommand("mp_restartgame 1");
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to restart the game during duel cleanup; restoring immediately.");
            CleanupDuelImmediately(mode);
        }
    }

    private void CompleteDuelCleanupAfterRestart(DuelControlMode mode)
    {
        ClearDuelEquipmentState();
        _duelSession.Clear();
        RestoreGameManagedDuelCvarsWithRetry();

        _duelCleanupState.Reset();
        _modeContext?.RequestStop?.Invoke();
    }

    private void CleanupDuelImmediately(DuelControlMode requestedMode = DuelControlMode.None)
    {
        var mode = requestedMode != DuelControlMode.None
            ? requestedMode
            : _duelSession.ControlMode != DuelControlMode.None
                ? _duelSession.ControlMode
                : _duelCleanupState.Mode;
        var hasRuntime = _duelModeEnabled ||
            _gameManagedDuelRuntimeActive ||
            mode != DuelControlMode.None ||
            _duelServerCvars.PendingRestoreCount > 0;
        if (_warmupRequested)
        {
            Server.ExecuteCommand("mp_warmup_end");
            _warmupRequested = false;
        }
        if (!hasRuntime) return;

        _gameManagedDuelRuntimeActive = false;
        _duelModeEnabled = false;
        _teamLockEnabled = false;
        _teamAssignments.Clear();
        _teamAssignmentBypass.Clear();
        TryUnpauseDuelDuringCleanup();
        ClearDuelEquipmentState();
        _duelSession.Clear();

        RestoreGameManagedDuelCvarsWithRetry();
        _duelCleanupState.Reset();
    }

    private void TryUnpauseDuelDuringCleanup()
    {
        if (_duelSession.Lifecycle != DuelLifecycle.Paused) return;
        try
        {
            Server.ExecuteCommand("mp_unpause_match");
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Failed to unpause game-managed duel during cleanup.");
        }
    }

    private void RestoreGameManagedDuelCvarsWithRetry()
    {
        _duelCvarRestorePending = _duelServerCvars.PendingRestoreCount > 0;
        if (!_duelCvarRestorePending)
        {
            return;
        }

        var failedAttempt = 0;
        var restored = _duelServerCvars.TryRestoreAll(3, failure =>
        {
            failedAttempt++;
            Logger.LogWarning(
                failure,
                "Game-managed duel cvar restore attempt {Attempt} failed; pending entries will be retried.",
                failedAttempt);
        });
        if (!restored)
        {
            Logger.LogError(
                "Game-managed duel cvars remain unresolved after bounded retries; " +
                "the periodic safety check will keep retrying: {PendingCvars}",
                string.Join(",", _duelServerCvars.PendingRestoreNames));
        }

        _duelCvarRestorePending = !restored;
    }

    private void RetryPendingGameManagedDuelCvarsAtSafePoint()
    {
        var hasActiveRuntime = _gameManagedDuelRuntimeActive ||
            _duelSession.ControlMode == DuelControlMode.GameManaged;
        if (!ShouldRetryPendingDuelCvars(hasActiveRuntime, _duelCvarRestorePending)) return;

        var restored = _duelServerCvars.RetryPendingAtSafePoint(failure =>
        {
            Logger.LogWarning(
                failure,
                "Deferred game-managed duel cvar restore failed; pending entries remain queued.");
        });
        if (restored)
        {
            Logger.LogInformation("All deferred game-managed duel cvars were restored.");
        }

        _duelCvarRestorePending = !restored;
        if (restored) _modeContext?.RequestStop?.Invoke();
    }

    private void ClearDuelEquipmentState()
    {
        _duelLoadoutGeneration++;
        _duelRoundSequence++;
        _duelPendingPrimary.Clear();
        _duelPendingSecondary.Clear();
        _duelCurrentPrimary.Clear();
        _duelCurrentSecondary.Clear();
        _duelAwpRequests.Clear();
        _duelRoundProtectionEndsAt = 0;
        _duelProtectionNoticeAt.Clear();
    }

    private void ActivateDuelRuntime(DuelGameConfig config)
    {
        if (!DuelRuntimePolicy.CanActivateRuntime(
                !_duelCvarRestorePending,
                _duelModeEnabled))
        {
            throw new InvalidOperationException("Previous duel CVar restore is incomplete.");
        }

        _duelPistolRounds = config.PistolRounds;
        _duelRifleRounds = config.RifleRounds;
        _duelSniperRounds = config.SniperRounds;
        _duelUtilityMode = config.UtilityMode;
        _duelFormalRound = 0;
        _duelLastAnnouncedStage = null;
        ClearDuelEquipmentState();
        var cvarPlan = DuelRuntimePolicy.BuildCvarPlan(config);
        _duelServerCvars.Apply(cvarPlan.Where(setting =>
            setting.Name is "mp_maxrounds" or "mp_roundtime" or "mp_roundtime_defuse" or "mp_roundtime_hostage"
            || _modeContext?.ModePreset?.ContainsKey(setting.Name) != true));
        _duelModeEnabled = true;
        Server.ExecuteCommand("mp_warmup_end");
        Server.ExecuteCommand("mp_restartgame 1");
    }

    private void EnforceTeamAssignments() => EnforceTeamAssignments(null);

    private void EnforceTeamAssignments(IEnumerable<CCSPlayerController>? players)
    {
        if (!_teamLockEnabled || _teamAssignments.Count == 0) return;
        if (_duelSession.ControlMode != DuelControlMode.GameManaged) return;

        var assignments = _teamAssignments.GetAlternateLookup<ReadOnlySpan<char>>();
        Span<char> idBuffer = stackalloc char[20]; // Maximum decimal length of a UInt64.
        foreach (var player in players ?? Utilities.GetPlayers())
        {
            if (!IsRealPlayer(player)) continue;
            if (!player.SteamID.TryFormat(idBuffer, out var length)) continue;
            var isParticipant = assignments.TryGetValue(idBuffer[..length], out var targetTeam);
            if (!isParticipant)
            {
                if (player.Team is not (CsTeam.Terrorist or CsTeam.CounterTerrorist)) continue;
                targetTeam = CsTeam.Spectator;
            }

            if (player.Team == targetTeam || player.TeamNum == (int)targetTeam) continue;

            var steamId = new string(idBuffer[..length]);
            try
            {
                _teamAssignmentBypass.Add(steamId);
                player.ChangeTeam(targetTeam);
                var message = isParticipant
                    ? $"已恢复到本局固定队伍 {TeamLabel(targetTeam)}。"
                    : "本局参赛名单已经锁定，你只能在观察者席观看。";
                CaorenCup.Contracts.CaorenCupChat.PrintToChat(player, StripChatTag(message));
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "Failed to enforce team assignment for {SteamId} to {Team}", steamId, targetTeam);
            }
            finally
            {
                _teamAssignmentBypass.Remove(steamId);
            }
        }
    }

    private HookResult OnJoinTeamCommand(CCSPlayerController? player, CommandInfo command)
    {
        if (!_teamLockEnabled || !IsRealPlayer(player)) return HookResult.Continue;
        if (_duelSession.ControlMode != DuelControlMode.GameManaged) return HookResult.Continue;

        var steamId = player!.SteamID.ToString();
        if (_teamAssignmentBypass.Contains(steamId)) return HookResult.Continue;

        var requestedTeam = command.ArgByIndex(1)?.Trim();
        if (_teamAssignments.TryGetValue(steamId, out var gameManagedTeam))
        {
            var requestedOriginalTeam = requestedTeam == ((int)gameManagedTeam).ToString();
            if (requestedOriginalTeam) return HookResult.Continue;

            CaorenCup.Contracts.CaorenCupChat.PrintToChat(player,
                $"本局参赛队伍已锁定，不能自行换队。你的固定队伍是 {TeamLabel(gameManagedTeam)}。");
            Server.NextFrame(EnforceTeamAssignments);
            return HookResult.Handled;
        }

        if (requestedTeam is not ("0" or "2" or "3")) return HookResult.Continue;
        CaorenCup.Contracts.CaorenCupChat.PrintToChat(player, "本局参赛名单已经锁定，非参赛者只能在观察者席观看。");
        return HookResult.Handled;
    }

    private HookResult OnDuelDropCommand(CCSPlayerController? player, CommandInfo command)
    {
        if (!_duelModeEnabled || !IsRealPlayer(player)) return HookResult.Continue;
        if (!DuelRuntimePolicy.ShouldBlockDrop(ActiveWeaponName(player)))
        {
            return HookResult.Continue;
        }

        CaorenCup.Contracts.CaorenCupChat.PrintToChat(player!, "单挑期间不能丢弃枪械。");
        return HookResult.Handled;
    }

    private DuelStage GetDuelStage()
    {
        var round = Math.Max(1, _duelFormalRound > 0 ? _duelFormalRound : _duelSession.ScoreCt + _duelSession.ScoreT + 1);
        if (round <= _duelPistolRounds) return DuelStage.Pistol;
        if (round <= _duelPistolRounds + _duelRifleRounds) return DuelStage.Rifle;
        return DuelStage.Sniper;
    }

    private int GetDuelStageRound(DuelStage stage)
    {
        var round = Math.Max(1, _duelFormalRound > 0 ? _duelFormalRound : _duelSession.ScoreCt + _duelSession.ScoreT + 1);
        return stage switch
        {
            DuelStage.Pistol => Math.Min(round, Math.Max(1, _duelPistolRounds)),
            DuelStage.Rifle => Math.Min(Math.Max(1, round - _duelPistolRounds), Math.Max(1, _duelRifleRounds)),
            DuelStage.Sniper => Math.Min(Math.Max(1, round - _duelPistolRounds - _duelRifleRounds), Math.Max(1, _duelSniperRounds)),
            _ => round
        };
    }

    private int GetDuelStageTotal(DuelStage stage)
    {
        return stage switch
        {
            DuelStage.Pistol => Math.Max(1, _duelPistolRounds),
            DuelStage.Rifle => Math.Max(1, _duelRifleRounds),
            DuelStage.Sniper => Math.Max(1, _duelSniperRounds),
            _ => 1
        };
    }

    private static string DuelStageLabel(DuelStage stage)
    {
        return stage switch
        {
            DuelStage.Pistol => "手枪",
            DuelStage.Rifle => "步枪",
            DuelStage.Sniper => "狙击枪",
            _ => "单挑"
        };
    }

    private void AnnounceDuelRound()
    {
        if (!_duelModeEnabled) return;
        var stage = GetDuelStage();
        var stageRound = GetDuelStageRound(stage);
        var stageTotal = GetDuelStageTotal(stage);
        Server.NextFrame(() =>
        {
            Server.ExecuteCommand($"css_csay {DuelStageLabel(stage)}第{stageRound}/{stageTotal}回合");
            if (_duelFormalRound == 1 || (_duelFormalRound > 1 && (_duelFormalRound - 1) % 8 == 0) || _duelLastAnnouncedStage != stage)
            {
                PrintToAllPlayers(SelectionStage() == null
                    ? $"当前是{DuelStageLabel(stage)}阶段，已是最后一回合。"
                    : $"当前是{DuelStageLabel(stage)}阶段，请用 /guns 查看下回合可选枪械。");
            }
            _duelLastAnnouncedStage = stage;
        });
    }

    private void StartDuelRoundProtection()
    {
        if (!_duelModeEnabled)
        {
            _duelRoundProtectionEndsAt = 0;
            _duelProtectionNoticeAt.Clear();
            return;
        }

        _duelRoundProtectionEndsAt = Server.CurrentTime + 0.6f;
        _duelProtectionNoticeAt.Clear();
    }

    private bool IsDuelRoundProtectionActive()
    {
        return _duelModeEnabled && _duelRoundProtectionEndsAt > 0 && Server.CurrentTime < _duelRoundProtectionEndsAt;
    }

    private void ShowDuelProtectionHitNotice(CCSPlayerController attacker)
    {
        var steamId = attacker.SteamID.ToString();
        var now = Server.CurrentTime;
        if (_duelProtectionNoticeAt.TryGetValue(steamId, out var lastAt) && now - lastAt < 0.35f) return;
        _duelProtectionNoticeAt[steamId] = now;

        var message = "开局保护中，本次命中不造成伤害";
        try { attacker.PrintToCenter($"[草台杯] {message}"); } catch { }
        try { CaorenCup.Contracts.CaorenCupChat.PrintToChat(attacker, StripChatTag(message)); } catch { }
    }

    private void RequestDuelWeapon(CCSPlayerController player, string alias, string weapon)
    {
        var stage = SelectionStage();
        if (stage is null)
        {
            ReplyToPlayer(player, "[草台杯] 已是最后一回合，无法预约换枪。");
            return;
        }
        var steamId = player.SteamID.ToString();
        if (stage == DuelStage.Pistol)
        {
            if (!DuelPistolAliases.Contains(alias))
            {
                ReplyToPlayer(player, "[草台杯] 当前是手枪阶段，请用 /guns 查看可选枪械。");
                return;
            }
            _duelPendingSecondary[steamId] = weapon;
            ReplyToPlayer(player, $"[草台杯] 已选择 {alias}，下回合生效。");
            return;
        }

        if (stage == DuelStage.Sniper)
        {
            if (alias != "ssg" && alias != "awp")
            {
                ReplyToPlayer(player, "[草台杯] 下回合为狙击阶段，只能选择 /ssg 或 /awp。");
                return;
            }
            _duelPendingPrimary[steamId] = weapon;
            ReplyToPlayer(player, $"[草台杯] 已选择 {alias}，下回合生效。");
            return;
        }

        if (!DuelRifleAliases.Contains(alias))
        {
            if (DuelPistolAliases.Contains(alias))
            {
                _duelPendingSecondary[steamId] = weapon;
                ReplyToPlayer(player, $"[草台杯] 已选择副武器 {alias}，下回合生效。");
                return;
            }
            ReplyToPlayer(player, "[草台杯] 当前是步枪阶段，请用 /guns 查看可选枪械。");
            return;
        }
        if (alias == "awp")
        {
            RequestDuelAwp(player);
            return;
        }

        DuelRuntimePolicy.QueuePrimary(_duelPendingPrimary, _duelAwpRequests, steamId, weapon);
        ReplyToPlayer(player, $"[草台杯] 已选择 {alias}，下回合生效。");
    }

    private void RequestDuelAwp(CCSPlayerController player)
    {
        var steamId = player.SteamID.ToString();
        var opponents = Utilities.GetPlayers()
            .Where(IsRealPlayer)
            .Where(p => p.Team != player.Team && (p.Team == CsTeam.Terrorist || p.Team == CsTeam.CounterTerrorist))
            .Select(p => p.SteamID.ToString())
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (opponents.Count == 0)
        {
            ReplyToPlayer(player, "[草台杯] 当前没有对方参赛玩家，不能申请 AWP。");
            return;
        }

        _duelAwpRequests[steamId] = new PendingAwpRequest
        {
            RequesterSteamId = steamId,
            RequesterTeam = player.Team,
            RequiredApprovals = opponents,
        };
        PrintToAllPlayers($"{SafePlayerName(player)} 申请下回合使用 AWP，对方所有玩家输入 /agree_awp 同意。");
    }

    private void ApplyDuelLoadoutsForRound(IEnumerable<CCSPlayerController> controllers)
    {
        if (!_duelModeEnabled) return;
        var stage = GetDuelStage();
        var players = controllers
            .Where(IsRealPlayer)
            .Where(player => player.Team == CsTeam.Terrorist || player.Team == CsTeam.CounterTerrorist)
            .ToList();
        var generation = ++_duelLoadoutGeneration;
        var round = _duelRoundSequence;
        var callbacks = players.ToDictionary(player => player.SteamID.ToString(), player => new DuelLoadoutCallback(
            generation, round, player.SteamID, player.PlayerPawn.Raw, (int)player.Team, player.EntityHandle.Raw, player.Slot));
        var inputs = players.Select(player =>
            {
                var steamId = player.SteamID.ToString();
                var primary = stage switch
                {
                    DuelStage.Pistol => string.Empty,
                    DuelStage.Rifle => GetPendingOrCurrent(_duelPendingPrimary, _duelCurrentPrimary, steamId, "weapon_ak47"),
                    DuelStage.Sniper => GetPendingOrCurrentSniper(steamId),
                    _ => string.Empty
                };
                var secondary = stage switch
                {
                    DuelStage.Sniper => string.Empty,
                    _ => GetPendingOrCurrent(_duelPendingSecondary, _duelCurrentSecondary, steamId, "weapon_usp_silencer")
                };
                return new DuelPlayerLoadoutInput(steamId, primary, secondary);
            })
            .ToList();
        var plans = DuelRuntimePolicy.BuildSteamBoundLoadoutPlans(stage, inputs);

        AddTimer(0.2f, () =>
        {
            if (_isUnloading || !_duelModeEnabled) return;
            if (generation != _duelLoadoutGeneration || round != _duelRoundSequence) return;
            foreach (var plan in plans.Values)
            {
                ApplyDuelLoadout(plan, stage, callbacks[plan.SteamId]);
            }
        }, TimerFlags.STOP_ON_MAPCHANGE);
    }

    private void ApplyDuelLoadout(
        DuelSteamBoundLoadoutPlan plan,
        DuelStage stage,
        DuelLoadoutCallback callback)
    {
        var player = Utilities.GetPlayerFromSlot(callback.Slot);
        if (player == null || !CanApplyDuelLoadoutContinuation(player, callback)) return;

        try
        {
            player.RemoveWeapons();
            player.GiveNamedItem("weapon_knife");
            if (!string.IsNullOrWhiteSpace(plan.Primary)) player.GiveNamedItem(plan.Primary);
            if (!string.IsNullOrWhiteSpace(plan.Secondary)) player.GiveNamedItem(plan.Secondary);
            if (stage == DuelStage.Pistol) GivePlayerKevlar(player);
            else player.GiveNamedItem("item_assaultsuit");
            GiveDuelUtilities(player);
            QueuePreferredDuelWeapon(player, plan.Rule, callback);
            if (Logger.IsEnabled(LogLevel.Debug))
            {
                AddTimer(0.05f, () => LogAppliedDuelLoadout(plan, callback), TimerFlags.STOP_ON_MAPCHANGE);
            }
        }
        catch (Exception ex)
        {
            Logger.LogDebug(ex, "Failed to apply duel loadout for {SteamId}", plan.SteamId);
        }
    }

    private void LogAppliedDuelLoadout(DuelSteamBoundLoadoutPlan plan, DuelLoadoutCallback callback)
    {
        var player = Utilities.GetPlayerFromSlot(callback.Slot);
        if (player == null || !CanApplyDuelLoadoutContinuation(player, callback)) return;
        Logger.LogDebug(
            "Duel loadout bound by SteamID {SteamId}: expected primary={Primary} secondary={Secondary}; actual={Actual}",
            plan.SteamId,
            plan.Primary,
            plan.Secondary,
            string.Join(",", WeaponNames(player)));
    }

    private void QueuePreferredDuelWeapon(
        CCSPlayerController player,
        DuelLoadoutRule rule,
        DuelLoadoutCallback callback)
    {
        var selection = new DuelPreferredWeaponSelection();
        Server.NextFrame(() =>
        {
            if (!CanApplyDuelLoadoutContinuation(player, callback)) return;
            if (!selection.TryIssue(ActiveWeaponName(player), rule)) return;
            var slotCommand = rule.PreferredSlot == DuelPreferredWeaponSlot.Primary ? "slot1" : "slot2";
            player.ExecuteClientCommand(slotCommand);
        });
    }

    private bool CanApplyDuelLoadoutContinuation(CCSPlayerController player, DuelLoadoutCallback callback)
    {
        if (!IsRealPlayer(player)) return false;
        return DuelRuntimePolicy.CanApplyDuelLoadoutCallback(new DuelLoadoutCallbackContext(
            callback.Generation,
            _duelLoadoutGeneration,
            callback.Round,
            _duelRoundSequence,
            _isUnloading,
            _duelModeEnabled,
            PlayerValid: true,
            player.PawnIsAlive,
            callback.SteamId,
            player.SteamID,
            callback.PawnHandle,
            player.PlayerPawn.Raw,
            callback.Team,
            (int)player.Team,
            callback.ControllerHandle,
            player.EntityHandle.Raw));
    }

    private static string GetPendingOrCurrent(
        Dictionary<string, string> pending,
        Dictionary<string, string> current,
        string steamId,
        string fallback)
    {
        if (pending.TryGetValue(steamId, out var pendingWeapon))
        {
            current[steamId] = pendingWeapon;
            pending.Remove(steamId);
            return pendingWeapon;
        }
        if (current.TryGetValue(steamId, out var currentWeapon)) return currentWeapon;
        current[steamId] = fallback;
        return fallback;
    }

    private string GetPendingOrCurrentSniper(string steamId)
    {
        if (_duelPendingPrimary.TryGetValue(steamId, out var pendingWeapon))
        {
            _duelPendingPrimary.Remove(steamId);
            if (IsDuelSniperWeapon(pendingWeapon))
            {
                _duelCurrentPrimary[steamId] = pendingWeapon;
                return pendingWeapon;
            }
        }
        if (_duelCurrentPrimary.TryGetValue(steamId, out var currentWeapon) && IsDuelSniperWeapon(currentWeapon)) return currentWeapon;
        _duelCurrentPrimary[steamId] = "weapon_awp";
        return "weapon_awp";
    }

    private void GiveDuelUtilities(CCSPlayerController player)
    {
        var utility = BuildDuelUtilities(player);
        foreach (var item in utility)
        {
            try { player.GiveNamedItem(item); }
            catch (Exception ex) { Logger.LogDebug(ex, "Failed to give duel utility {Utility}", item); }
        }
    }

    private List<string> BuildDuelUtilities(CCSPlayerController player)
    {
        var pool = new List<string> { "weapon_hegrenade", "weapon_smokegrenade", "weapon_incgrenade", "weapon_flashbang" };
        var count = _duelUtilityMode switch
        {
            "random1" => 1,
            "random2" => 2,
            "random3" => 3,
            "full" => 4,
            _ => 0
        };
        if (count <= 0) return new List<string>();
        if (_duelUtilityMode == "full") return pool;
        var result = new List<string>();
        while (result.Count < count && pool.Count > 0)
        {
            var index = _duelRandom.Next(pool.Count);
            result.Add(pool[index]);
            pool.RemoveAt(index);
        }
        return result;
    }

    private static void GivePlayerKevlar(CCSPlayerController player)
    {
        var pawn = player.PlayerPawn.Value;
        if (pawn == null || !pawn.IsValid) return;
        pawn.ArmorValue = 100;
        var itemServices = pawn.ItemServices?.As<CCSPlayer_ItemServices>();
        if (itemServices is not null)
        {
            itemServices.HasHelmet = false;
        }
        player.PawnHasHelmet = false;
        try
        {
            Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_ArmorValue");
        }
        catch
        {
            try
            {
                Utilities.SetStateChanged(pawn, "CCSPlayerPawnBase", "m_ArmorValue");
            }
            catch { }
        }
        try
        {
            Utilities.SetStateChanged(player, "CCSPlayerController", "m_bPawnHasHelmet");
        }
        catch { }
    }

    private static bool IsDuelSniperWeapon(string weapon)
    {
        return string.Equals(weapon, "weapon_awp", StringComparison.OrdinalIgnoreCase)
            || string.Equals(weapon, "weapon_ssg08", StringComparison.OrdinalIgnoreCase);
    }

    private void OnMapStart(string _mapName)
    {
        var context = _modeContext;
        if (_isUnloading) return;
        _activationMap = null;
        _duelLoadoutGeneration++;
        _duelRoundSequence++;
        MapStartLifecycleSchedule(() =>
        {
            if (_isUnloading) return;
            if (context != null && ReferenceEquals(_modeContext, context))
            {
                if (_gameManagedDuelRuntimeActive)
                    AbortGameManagedDuel("比赛中发生换图，本次不计算胜负", immediateRestore: true);
                else CleanupDuelImmediately();
                context.RequestStop?.Invoke();
            }
            StartDuelSafetyTimer();
        });
    }
    private void ShowDuelMapHelp(Action<string> reply)
    {
        reply("用法：/duel map <序号|地图名|创意工坊ID>");
        reply("示例：/duel map 1 或 /duel map AIM Map 或 /duel map 3084291314");
        for (var i = 0; i < DuelWorkshopMaps.Length; i++)
        {
            var map = DuelWorkshopMaps[i];
            reply($"{i + 1}. {map.Name} ({map.WorkshopId})");
        }
    }

    private static DuelWorkshopMap? ResolveDuelWorkshopMap(string input)
    {
        var value = input.Trim();
        if (int.TryParse(value, out var index) && index >= 1 && index <= DuelWorkshopMaps.Length)
        {
            return DuelWorkshopMaps[index - 1];
        }

        return DuelWorkshopMaps.FirstOrDefault(map =>
            string.Equals(map.WorkshopId, value, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(map.Name, value, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(SlugifyDuelMapName(map.Name), SlugifyDuelMapName(value), StringComparison.OrdinalIgnoreCase));
    }

    private static string SlugifyDuelMapName(string value)
    {
        return new string(value
            .Where(char.IsLetterOrDigit)
            .Select(char.ToLowerInvariant)
            .ToArray());
    }

    private void ReplyToPlayer(CCSPlayerController? player, string message)
    {
        if (player == null) return;
        Server.NextFrame(() =>
        {
            if (!ShouldProcessPluginContinuation(_isUnloading)) return;
            try
            {
                if (player.IsValid) CaorenCup.Contracts.CaorenCupChat.PrintToChat(player, StripChatTag(message));
            }
            catch (Exception ex)
            {
                Logger.LogDebug(ex, "Failed to print chat message to player");
            }
        });
    }
}

internal sealed record DuelWorkshopMap(string Name, string WorkshopId);

internal sealed class PendingAwpRequest
{
    public string RequesterSteamId { get; set; } = string.Empty;
    public CsTeam RequesterTeam { get; set; }
    public List<string> RequiredApprovals { get; set; } = new();
    public HashSet<string> Approvals { get; set; } = new(StringComparer.Ordinal);
}
