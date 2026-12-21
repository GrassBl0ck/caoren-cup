using CaorenCup.Contracts.MatchRuntime;
using CaorenCupPlugin.MatchRuntime;
using CaorenCupPlugin.Practice;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Events;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;

namespace CaorenCupPlugin;

[MinimumApiVersion(367)]
public sealed partial class CaorenCupPlugin : BasePlugin, ICaorenCupHostedMatchAdministration
{
    public override string ModuleName => "CaorenCup Command Center Bridge";
    public override string ModuleVersion => "2.8.12";
    public override string ModuleAuthor => "CaorenCup";
    public override string ModuleDescription => "Bridge trusted CS2 identity, score and match stats to the CaorenCup web command center.";

    private readonly HttpClient _http = new(new HttpClientHandler { AllowAutoRedirect = false });
    private bool _observedLocalMatchActive;
    private string? _webStartedInfectionMatchId;
    private string? _observedWaitingMode;
    private readonly HeartbeatResponseOrder _heartbeatResponseOrder = new();
    private readonly string _heartbeatInstanceId = Guid.NewGuid().ToString("N");
    private readonly string _heartbeatStartedAtTicks = DateTime.UtcNow.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
    private readonly HeartbeatCommandTransactionGate _heartbeatCommandTransactions = new();
    private readonly Dictionary<string, LocalPlayerStats> _stats = new();
    private readonly Dictionary<string, int> _roundHealthBySteamId = new(StringComparer.Ordinal);
    private readonly Dictionary<ulong, PlayerButtons> _previousButtonsBySteamId = new();
    private readonly JsonSerializerOptions _jsonOptions = CreatePluginJsonOptions();
    private readonly List<CounterStrikeSharp.API.Modules.Timers.Timer> _timers = new();
    private CounterStrikeSharp.API.Modules.Timers.Timer? _teamAssignmentsSafetyTimer;
    private readonly PluginTelemetryBatchBuffer _telemetryBatch = new(PluginTelemetryPolicy.MaxBufferedEvents);
    private readonly Channel<PluginOutboundMessage> _outboundQueue = Channel.CreateBounded<PluginOutboundMessage>(new BoundedChannelOptions(PluginTelemetryPolicy.OutboundQueueCapacity)
    {
        SingleReader = true,
        SingleWriter = false,
        FullMode = BoundedChannelFullMode.Wait
    });
    private readonly CancellationTokenSource _outboundCts = new();
    private Task? _outboundWorker;
    private CaorenConfig _config = new();
    private string? _currentMatchId;
    private int _currentRound;
    private string? _trackedCoreMatchId;
    private long _trackedCoreRoundTimeline;
    private readonly SortedDictionary<int, CoreRoundCheckpoint> _coreRoundCheckpoints = [];
    private sealed record CoreRoundCheckpoint(int ScoreCt, int ScoreT, Dictionary<string, BridgePlayerStats> Players);
    private int _scoreCt;
    private int _scoreT;
    private long _eventSequence;
    private DateTime _lastPlayerHurtWarningUtc = DateTime.MinValue;
    private readonly Dictionary<string, CsTeam> _teamAssignments = new(StringComparer.Ordinal);
    private readonly HashSet<string> _teamAssignmentBypass = new(StringComparer.Ordinal);
    private readonly Dictionary<string, WebPlayerState> _webPlayersBySteamId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RegistrationDraft> _registrationDrafts = new(StringComparer.Ordinal);
    private readonly HashSet<string> _lobbySteamIds = new(StringComparer.Ordinal);
    private readonly object _webStateLock = new();
    private readonly List<WebPlayerState> _lastNoticeMissingTargets = new();
    private bool _teamLockEnabled;
    private int _teamAssignmentsValidFromRound;
    private int _teamAssignmentsValidUntilRound;
    private bool _roundStartedDuringLocalMatch;
    private volatile bool _isUnloading;
    private bool _hasSuccessfulLobbyStateSync;
    private LobbyReminderMode _lobbyReminderMode;
    private bool _demoRecording;
    private string? _demoRecordingName;
    private string? _demoAttemptedMatchId;
    private long _demoAttemptedTimeline;
    private DateTimeOffset _lastSuccessfulLobbyStateSync;
    private int _webStateRefreshInProgress;
    private int _webStateGeneration;
    private sealed class RegistrationDraft
    {
        public required string SteamId { get; init; }
        public required string Name { get; init; }
        public string? LoginName { get; set; }
        public bool WaitingForPassword { get; set; }
        public CounterStrikeSharp.API.Modules.Timers.Timer? Timer { get; set; }
    }

    private const string DefaultNoticeSound = "training/bell_normal.vsnd_c";
    private static readonly TimeSpan LobbyStateMaxAge = TimeSpan.FromSeconds(15);
    private static Action<Action> MapStartLifecycleSchedule => Server.NextWorldUpdate;
    internal static readonly HashSet<string> AllowedBridgeServerCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "css_ammo",
        "css_armor",
        "css_aura",
        "css_cash",
        "css_dj",
        "css_hpcap",
        "reset_plu",
        "css_dmg",
        "css_incdmg",
        "css_bleed",
        "css_kh",
        "css_kb",
        "css_lhimm",
        "css_smoke",
        "css_esp",
        "css_ffire",
        "css_fh",
        "css_wspd",
        "css_bq",
        "mp_maxrounds",
        "mp_winlimit",
        "mp_roundtime",
        "mp_freezetime",
        "mp_round_restart_delay",
        "mp_match_can_clinch",
        "mp_free_armor",
        "mp_halftime",
        "mp_autoteambalance",
        "mp_limitteams",
        "sv_showimpacts",
        "sv_showimpacts_time",
        "mp_warmup_end",
        "mp_warmup_start",
        "mp_warmuptime",
        "mp_warmup_pausetimer",
        "mp_restartgame",
        "changelevel",
        "host_workshop_map",
        "wp_refresh"
};

    public override void Load(bool hotReload)
    {
        _isUnloading = false;
        LoadConfig();
        _http.BaseAddress = BridgeServerCommandPolicy.ParseBackendAddress(_config.CommandCenterBaseUrl);
        CaorenCupMatchAdministration.PublishHosted(this);
        _practiceRuntime = new PracticeRuntime();
        _practiceLineups = new PracticeLineupStore(Path.Combine(ModuleDirectory, "practice-lineups"));
        AddCommand(AbilitySyncProtocol.AckCommandName, "内部异能同步确认", OnAbilitySyncAckCommand);
        AddCommand(AbilityRuntimeProtocol.ReadyCommandName, "内部异能运行时就绪", OnAbilityRuntimeReadyCommand);
        var registerFormalCommands = _config.CaorenMatchRuntimeEnabled || IsManagedFormalInstance;
        CaorenCupMatchAuthority.BridgeCompatibilityCommandsEnabled = registerFormalCommands && !MatchRuntimeOwnership.IsMatchZyLoaded;
        if (registerFormalCommands) RegisterMatchCompatibilityCommands();
        _http.DefaultRequestHeaders.Remove("x-caoren-plugin-token");
        _http.DefaultRequestHeaders.Add("x-caoren-plugin-token", _config.PluginToken);

        AddCommand("css_ccbind", "请在客户端登录。绑定 Steam 请点「绑定此账号」。", OnGameBindCommand);
        AddCommand("css_ccreg", "查看客户端注册指引。用法：/ccreg", OnGameRegistrationCommand);
        AddCommand("css_ccstate", "查看草人杯指挥台连接状态", OnStateCommand);
        AddCommand("css_ccsnapshot", "手动向草人杯指挥台推送一次战绩快照", OnSnapshotCommand);
        AddCommand("css_notice", "向草人杯玩家发送醒目提示。用法：/notice all|undercover|und|detective|det|task|nor [内容]", OnNoticeCommand);
        AddCommand("css_lobbyreminder", "控制大厅验证提醒。用法：/lobbyreminder 0|1|2", OnLobbyReminderCommand);
        RegisterEventHandler<EventRoundStart>(CaptureLocalMatchAtRoundStart, HookMode.Pre);
        RegisterListener<Listeners.OnTick>(OnTick);
        RegisterListener<Listeners.OnMapStart>(OnMapStart);
        RegisterListener<Listeners.OnMapEnd>(StopDemoRecordingIfNeeded);
        RegisterEventHandler<EventCsWinPanelMatch>((_, _) =>
        {
            StopDemoRecordingIfNeeded();
            return HookResult.Continue;
        });
        RegisterEventHandler<EventPlayerChat>(OnRegistrationChat);
        RegisterEventHandler<EventPlayerDisconnect>(OnRegistrationDisconnect);
        RegisterListener<Listeners.OnClientDisconnect>(slot => _arrivals.Remove(slot));
        RegisterEventHandler<EventPlayerConnectFull>((connection, _) =>
        {
            var player = connection.Userid;
            if (!IsRealPlayer(player)) return HookResult.Continue;

            TrackDesktopArrival(player!);
            if (_lobbyReminderMode == LobbyReminderMode.RequireBinding)
            {
                _nextBindingReminder.Remove(player!.SteamID.ToString());
                Server.NextFrame(TickBindingAdmission);
                RequestMatchStateHeartbeat();
            }
            return HookResult.Continue;
        });
        AddCommandListener("jointeam", OnJoinTeamCommand, HookMode.Pre);
        _outboundWorker = Task.Run(() => ProcessOutboundQueueAsync(_outboundCts.Token));
        SkinAccountDirectory.Publish(ReadSkinAccount);

        _timers.Add(AddTimer(Math.Max(3, _config.HeartbeatSeconds), () =>
        {
            if (!_isUnloading) _ = SendHeartbeatAsync();
        }, TimerFlags.REPEAT));
        _timers.Add(AddTimer(Math.Max(5, _config.HeartbeatSeconds), () =>
        {
            if (!_isUnloading && ShouldPublishMatchTelemetry()) _ = SendSnapshotAsync();
        }, TimerFlags.REPEAT));
        _timers.Add(AddTimer(1.0f, () =>
        {
            if (_isUnloading) return;
            QueueCrouchSamples();
            FlushTelemetryBatch();
        }, TimerFlags.REPEAT | TimerFlags.STOP_ON_MAPCHANGE));
        StartTeamAssignmentsSafetyTimer();
        _timers.Add(AddTimer(5.0f, () =>
        {
            if (!_isUnloading) _ = RefreshWebStateAsync();
        }, TimerFlags.REPEAT));
        _timers.Add(AddTimer(1.0f, () =>
        {
            if (_isUnloading) return;
            var mode = CaorenCupCoreAccess.TryGet()?.GameModes.State;
            if (_demoRecording && (mode?.Lifecycle != GameModeLifecycleState.Live || mode.MatchId != _demoAttemptedMatchId))
                StopDemoRecording();
            ShowLobbyEntryReminders();
            TickBindingAdmission();
        }, TimerFlags.REPEAT));

        Logger.LogInformation("{Name} loaded. CommandCenter={BaseUrl}", ModuleName, _config.CommandCenterBaseUrl);
        _timers.Add(AddTimer(1.0f, () =>
        {
            if (_isUnloading || !RuntimeOwnsMatch) return;
            RefreshRuntimeRosterPlayers();
            TryStartReadyMatch();
        }, TimerFlags.REPEAT));
        if (IsManagedFormalInstance)
        {
            // The engine has no player list during plugin load. Map or player callbacks and
            // the admission timer will enforce this mode after the engine comes up.
            _bindingReminderMatchId = Environment.GetEnvironmentVariable("CAOREN_FORMAL_MATCH_ID");
            _lobbyReminderMode = LobbyReminderMode.RequireBinding;
        }
        _ = RefreshWebStateAsync();
    }

    public override void Unload(bool hotReload)
    {
        SkinAccountDirectory.Clear(ReadSkinAccount);
        RandomSkillKeyDirectory.Clear(this);
        _skinAccounts = null;
        CleanupAuthority("plugin unload");
        StopDemoRecordingIfNeeded();
        CaorenCupMatchAuthority.BridgeCompatibilityCommandsEnabled = false;
        _isUnloading = true;
        CaorenCupMatchAdministration.WithdrawHosted(this);
        _arrivals.Clear();
        _nextBindingReminder.Clear();
        StopTimers();
        RemoveCommandListener("jointeam", OnJoinTeamCommand, HookMode.Pre);
        _outboundCts.Cancel();
        ClearLobbyReminderState();
        _http.Dispose();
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
                Logger.LogDebug(ex, "Failed to stop CaorenCup plugin timer");
            }
        }

        _timers.Clear();
        _teamAssignmentsSafetyTimer = null;
    }

    private void StartTeamAssignmentsSafetyTimer()
    {
        if (_teamAssignmentsSafetyTimer != null)
        {
            _timers.Remove(_teamAssignmentsSafetyTimer);
            try
            {
                _teamAssignmentsSafetyTimer.Kill();
            }
            catch (Exception ex)
            {
                Logger.LogDebug(ex, "Failed to replace team assignment safety timer");
            }
        }

        _teamAssignmentsSafetyTimer = AddTimer(1.0f, () =>
        {
            if (_isUnloading) return;
            EnforceTeamAssignments();
        }, TimerFlags.REPEAT | TimerFlags.STOP_ON_MAPCHANGE);
        _timers.Add(_teamAssignmentsSafetyTimer);
    }

    private void LoadConfig()
    {
        var path = Path.Combine(ModuleDirectory, "caoren_config.json");
        if (!File.Exists(path))
        {
            _config = new CaorenConfig();
            Directory.CreateDirectory(ModuleDirectory);
            File.WriteAllText(path, JsonSerializer.Serialize(_config, new JsonSerializerOptions { WriteIndented = true }));
            Logger.LogWarning("caoren_config.json not found. A default config was created at {Path}", path);
            return;
        }

        var text = File.ReadAllText(path);
        _config = JsonSerializer.Deserialize<CaorenConfig>(text, _jsonOptions) ?? new CaorenConfig();
    }

    private void OnGameRegistrationCommand(CCSPlayerController? player, CommandInfo command)
    {
        if (!IsRealPlayer(player))
        {
            CaorenCupChat.PrintToConsole("这条指令只能由玩家在游戏内执行。");
            return;
        }

        var steamId = player!.SteamID.ToString();
        CancelRegistration(steamId);
        ReplyToPlayer(player, "打开草台杯客户端，点「登录 / 注册」，用邮箱注册账号。已有账号可直接登录。");
    }

    private HookResult OnRegistrationChat(EventPlayerChat @event, GameEventInfo info)
    {
        var player = Utilities.GetPlayerFromUserid(@event.Userid);
        if (player == null || !player.IsValid || player.IsBot) return HookResult.Continue;
        var steamId = player.SteamID.ToString();
        if (!_registrationDrafts.TryGetValue(steamId, out var draft)) return HookResult.Continue;

        var text = (@event.Text ?? string.Empty).Trim();
        if (draft.Timer != null) draft.Timer.Kill();
        if (text.Equals("cancel", StringComparison.OrdinalIgnoreCase))
        {
            CancelRegistration(steamId);
            ReplyToPlayer(player, "[草人杯] 已取消注册。密码输入不会被记录到服务器日志。");
            return HookResult.Handled;
        }
        if (text.Length == 0)
        {
            ArmRegistrationTimeout(draft);
            ReplyToPlayer(player, draft.WaitingForPassword ? "[草人杯] 密码不能为空，请重新输入；输入 cancel 取消。" : "[草人杯] 账号名不能为空，请重新输入；输入 cancel 取消。");
            return HookResult.Handled;
        }

        if (!draft.WaitingForPassword)
        {
            draft.LoginName = text;
            draft.WaitingForPassword = true;
            ArmRegistrationTimeout(draft);
            ReplyToPlayer(player, "[草人杯] 请输入密码（8-128位）；输入 cancel 取消。密码不会写入服务器日志。");
            return HookResult.Handled;
        }

        _registrationDrafts.Remove(steamId);
        _ = SubmitGameRegistrationAsync(player, draft, text);
        return HookResult.Handled;
    }

    private HookResult OnRegistrationDisconnect(EventPlayerDisconnect @event, GameEventInfo info)
    {
        var player = @event.Userid;
        var steamId = @event.Xuid != 0 ? @event.Xuid.ToString()
            : player?.IsValid == true ? player.SteamID.ToString() : string.Empty;
        if (!string.IsNullOrWhiteSpace(steamId))
        {
            CancelRegistration(steamId);
            _nextBindingReminder.Remove(steamId);
        }
        return HookResult.Continue;
    }

    private void ArmRegistrationTimeout(RegistrationDraft draft)
    {
        draft.Timer?.Kill();
        draft.Timer = AddTimer(120.0f, () =>
        {
            if (_registrationDrafts.Remove(draft.SteamId))
            {
                var player = FindPlayerBySteamId(draft.SteamId);
                if (player != null) ReplyToPlayer(player, "[草人杯] 注册输入超时，已取消。");
            }
        }, TimerFlags.STOP_ON_MAPCHANGE);
    }

    private void CancelRegistration(string steamId)
    {
        if (_registrationDrafts.Remove(steamId, out var draft)) draft.Timer?.Kill();
    }

    private async Task SubmitGameRegistrationAsync(CCSPlayerController player, RegistrationDraft draft, string password)
    {
        try
        {
            using var response = await _http.PostAsJsonAsync("api/plugin/account-register", new
            {
                steamId = draft.SteamId,
                name = draft.Name,
                loginName = draft.LoginName,
                password,
            }, _jsonOptions);
            var body = await response.Content.ReadAsStringAsync();
            if (!ShouldProcessPluginContinuation(_isUnloading)) return;
            if (response.IsSuccessStatusCode)
            {
                var result = JsonSerializer.Deserialize<PluginAccountRegisterResponse>(body, _jsonOptions);
                ReplyToPlayer(player, $"[草人杯] 注册成功。账号：{result?.LoginName ?? draft.LoginName}。请用这个账号登录草台杯客户端。");
                return;
            }
            var error = ExtractErrorMessage(body);
            var message = error switch
            {
                "account_exists" => "这个 Steam 账号已注册。请在客户端登录，忘记密码可用已绑定的邮箱找回。",
                "account_registration_on_web" => "请打开草台杯客户端，点「登录 / 注册」，用邮箱注册账号。",
                "login_name_taken" => "账号名已被占用，请重新执行 /ccreg。",
                "login_name_invalid" => "账号名格式无效，请重新执行 /ccreg。",
                "password_invalid" => "密码长度必须为 8-128 位，请重新执行 /ccreg。",
                _ => "注册失败，请稍后重新执行 /ccreg。",
            };
            ReplyToPlayer(player, $"[草人杯] {message}");
        }
        catch
        {
            if (ShouldProcessPluginContinuation(_isUnloading)) ReplyToPlayer(player, "[草人杯] 注册失败，请稍后在客户端重试。");
        }
    }

    private CCSPlayerController? FindPlayerBySteamId(string steamId) => Utilities.GetPlayers().FirstOrDefault(player => IsRealPlayer(player) && player.SteamID.ToString() == steamId);

    private void OnGameBindCommand(CCSPlayerController? player, CommandInfo command)
    {
        if (!IsRealPlayer(player))
        {
            CaorenCupChat.PrintToConsole("这条指令只能由玩家在游戏内执行。");
            return;
        }

        var steamId = player!.SteamID.ToString();
        var purpose = GameCodePurpose(command.ArgCount, command.ArgCount == 2 ? command.ArgByIndex(1) : "");
        if (purpose == null)
        {
            ReplyToPlayer(player, "请在客户端登录。绑定 Steam 请点「绑定此账号」。");
            return;
        }
        _ = RequestGameBindCodeAsync(player, steamId, SafePlayerName(player), purpose);
    }

    internal static string? GameCodePurpose(int count, string argument) => count switch
    {
        1 => "login",
        2 when string.Equals(argument, "bind", StringComparison.OrdinalIgnoreCase) => "bind",
        _ => null
    };

    internal static async Task<string?> ReadPausedPlayerMessageAsync(HttpResponseMessage response, string purpose)
    {
        if (response.StatusCode != System.Net.HttpStatusCode.Forbidden) return null;
        var error = await response.Content.ReadFromJsonAsync<PluginApiResponse>();
        if (error is not { Success: false, Error: "web_players_paused" }) return null;
        return purpose == "bind"
            ? "请在草台杯客户端点「绑定此账号」，再从客户端进入游戏。"
            : "请在草台杯客户端点「登录 / 注册」，无需登录码。";
    }

    private async Task RequestGameBindCodeAsync(CCSPlayerController player, string steamId, string name, string purpose)
    {
        if (!ShouldProcessPluginContinuation(_isUnloading)) return;
        var label = purpose == "login" ? "登录码" : "绑定码";
        try
        {
            using var response = await _http.PostAsJsonAsync("api/plugin/game-login-code",
                new { steamId, name, purpose }, _jsonOptions);
            if (!ShouldProcessPluginContinuation(_isUnloading)) return;
            if (await ReadPausedPlayerMessageAsync(response, purpose) is { } message)
            {
                if (ShouldProcessPluginContinuation(_isUnloading)) ReplyToPlayer(player, message);
                return;
            }
            if (response.IsSuccessStatusCode)
            {
                var result = await response.Content.ReadFromJsonAsync<PluginGameLoginCodeResponse>(_jsonOptions);
                if (!ShouldProcessPluginContinuation(_isUnloading)) return;
                if (result?.Success == true && result.Purpose == purpose && result.SteamId == steamId &&
                    !string.IsNullOrWhiteSpace(result.Code) && result.ExpiresInSeconds > 0)
                {
                    ShowGameBindCodeNotice(player, steamId, purpose, result.Code, result.ExpiresInSeconds);
                    return;
                }
            }
            ReplyToPlayer(player, $"暂时无法获取{label}，请稍后重试。");
        }
        catch (Exception ex)
        {
            if (!ShouldProcessPluginContinuation(_isUnloading)) return;
            ReplyToPlayer(player, $"暂时无法获取{label}，请稍后重试。");
            Logger.LogWarning("Game code request failed: {ErrorType}", ex.GetType().Name);
        }
    }

    private void OnStateCommand(CCSPlayerController? player, CommandInfo command)
    {
        ReplyToPlayer(player, "[草人杯] 正在检查指挥台连接状态，请稍等...");
        _ = SendHeartbeatAsync(null);
    }

    private void OnSnapshotCommand(CCSPlayerController? player, CommandInfo command)
    {
        if (!ShouldPublishMatchTelemetry())
        {
            const string disabledMessage = "[草台杯] 等人或游戏内独立比赛期间不发送正式赛快照。";
            if (player == null) CaorenCupChat.PrintToConsole(StripChatTag(disabledMessage));
            else ReplyToPlayer(player, disabledMessage);
            return;
        }

        ReplyToPlayer(player, "[草人杯] 正在推送当前快照，请稍等...");
        _ = SendSnapshotAsync(null);
    }

    private void OnNoticeCommand(CCSPlayerController? player, CommandInfo command)
    {
        if (player != null && !AdminManager.PlayerHasPermissions(player, "@css/root"))
        {
            ReplyToPlayer(player, "[草人杯] 你没有权限使用 /notice。");
            return;
        }

        if (command.ArgCount < 2)
        {
            ReplyToPlayer(player, "[草人杯] 用法：/notice all|undercover|und|detective|det|task|nor [提示内容]");
            return;
        }

        var target = command.ArgByIndex(1)?.Trim().ToLowerInvariant() ?? string.Empty;
        var message = BuildNoticeMessage(command);
        _ = SendNoticeAsync(player, target, message);
    }

    private void OnLobbyReminderCommand(CCSPlayerController? player, CommandInfo command)
    {
        if (!IsRealPlayer(player))
        {
            CaorenCupChat.PrintToConsole("这条指令只能由玩家在游戏内执行。");
            return;
        }

        if (!AdminManager.PlayerHasPermissions(player!, "@css/root"))
        {
            ReplyToPlayer(player, "[草人杯] 你没有权限使用 /lobbyreminder。");
            return;
        }

        if (command.ArgCount < 2)
        {
            ReplyToPlayer(player, $"大厅验证提醒当前为 {(int)_lobbyReminderMode}：{DescribeLobbyReminder(_lobbyReminderMode)}。");
            return;
        }

        if (command.ArgCount != 2 || !LobbyReminderPolicy.TryParseMode(command.ArgByIndex(1), out var mode))
        {
            ReplyToPlayer(player, "用法：/lobbyreminder 0|1|2（关闭、软提醒、绑定候场）。");
            return;
        }

        SetLobbyReminderMode(mode);
        PrintToAllPlayers($"大厅验证提醒已切换为 {(int)mode}：{DescribeLobbyReminder(mode)}。");
    }

    private string BuildNoticeMessage(CommandInfo command)
    {
        if (command.ArgCount <= 2) return string.Empty;

        var parts = new List<string>();
        for (var i = 2; i < command.ArgCount; i++)
        {
            var part = command.ArgByIndex(i);
            if (!string.IsNullOrWhiteSpace(part)) parts.Add(part.Trim());
        }
        return string.Join(" ", parts).Trim();
    }

    private static PlayerEquipmentSnapshot PlayerEquipment(CCSPlayerController? player)
    {
        var pawn = player?.PlayerPawn?.Value;
        var weaponServices = pawn?.WeaponServices;
        var activeWeapon = weaponServices?.ActiveWeapon.Value;
        var hasHelmet = false;
        try
        {
            dynamic dynPawn = pawn!;
            hasHelmet = dynPawn.HasHelmet;
        }
        catch
        {
            hasHelmet = false;
        }
        var weapons = Array.Empty<string>();
        try
        {
            weapons = weaponServices?.MyWeapons
                .Select(handle => handle.Value?.DesignerName ?? string.Empty)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .ToArray() ?? Array.Empty<string>();
        }
        catch
        {
            weapons = activeWeapon?.DesignerName is { Length: > 0 } name ? new[] { name } : Array.Empty<string>();
        }

        return new PlayerEquipmentSnapshot
        {
            ActiveWeapon = activeWeapon?.DesignerName ?? string.Empty,
            Weapons = weapons,
            GrenadeCount = CountGrenades(weapons),
            ActiveWeaponIsKnife = IsKnifeWeapon(activeWeapon?.DesignerName),
            Armor = pawn?.ArmorValue ?? 0,
            HasHelmet = hasHelmet
        };
    }

    private HookResult CaptureLocalMatchAtRoundStart(EventRoundStart @event, GameEventInfo info)
    {
        // Core may release local ownership in its post hook for the cleanup restart.
        _roundStartedDuringLocalMatch = ObserveLocalMatchOnGameThread();
        return HookResult.Continue;
    }

    [GameEventHandler]
    public HookResult OnRoundStart(EventRoundStart @event, GameEventInfo info)
    {
        var startedDuringLocalMatch = _roundStartedDuringLocalMatch;
        _roundStartedDuringLocalMatch = false;
        if (!ShouldPublishMatchTelemetry() || startedDuringLocalMatch) return HookResult.Continue;
        if (ObserveAuthoritativeRoundStart()) return HookResult.Continue;
        var mode = CaorenCupCoreAccess.TryGet()?.GameModes.State;
        if (!TrackCoreMatchRound(mode)) _currentRound++;
        RefreshRoundHealthState();
        EnforceTeamAssignments();
        QueueEvent("round_start", new
        {
            round = _currentRound,
            mapName = SafeMapName(),
            players = BuildLivePlayers()
        });
        _ = DrainDeferredHeartbeatCommandsAsync();
        return HookResult.Continue;
    }

    [GameEventHandler]
    public HookResult OnPlayerDeath(EventPlayerDeath @event, GameEventInfo info)
    {
        if (InChaosCarnival() || !ShouldPublishMatchTelemetry()) return HookResult.Continue;
        var victim = @event.Userid;
        var attacker = @event.Attacker;
        var assister = @event.Assister;
        if (!IsRealPlayer(victim)) return HookResult.Continue;

        var victimSteamId = victim!.SteamID.ToString();
        var victimTeam = TeamName(victim.TeamNum);

        string? attackerSteamId = null;
        string? attackerTeam = null;
        var isFriendlyKill = false;
        if (IsRealPlayer(attacker) && attacker!.SteamID != victim.SteamID)
        {
            attackerSteamId = attacker.SteamID.ToString();
            attackerTeam = TeamName(attacker.TeamNum);
            isFriendlyKill = IsSamePlayableSide(attackerTeam, victimTeam);
            if (IsEnemySideKill(attackerTeam, victimTeam))
            {
                EnsureLocalStats(attackerSteamId, SafePlayerName(attacker)).Kills++;
            }
        }
        if (!isFriendlyKill) EnsureLocalStats(victimSteamId, SafePlayerName(victim)).Deaths++;

        string? assisterSteamId = null;
        if (IsRealPlayer(assister) && assister!.SteamID != victim.SteamID && assister.SteamID.ToString() != attackerSteamId && IsEnemySideKill(attackerTeam, victimTeam))
        {
            assisterSteamId = assister.SteamID.ToString();
            EnsureLocalStats(assisterSteamId, SafePlayerName(assister)).Assists++;
        }

        var attackerEquipment = PlayerEquipment(attacker);
        var victimEquipment = PlayerEquipment(victim);

        QueueEvent("player_death", new
        {
            round = _currentRound,
            attackerSteamId,
            attackerTeam,
            attackerSpeed = PlayerHorizontalSpeed(attacker),
            victimSteamId,
            victimTeam,
            assisterSteamId,
            headshot = @event.Headshot,
            weapon = @event.Weapon,
            attackerEquipment,
            victimEquipment,
            victimActiveWeaponIsKnife = victimEquipment.ActiveWeaponIsKnife,
            victimGrenadeCount = victimEquipment.GrenadeCount,
            mapName = SafeMapName()
        });
        return HookResult.Continue;
    }

    [GameEventHandler]
    public HookResult OnWeaponFire(EventWeaponFire @event, GameEventInfo info)
    {
        if (InChaosCarnival() || !ShouldPublishMatchTelemetry()) return HookResult.Continue;
        var player = @event.Userid;
        if (!IsRealPlayer(player)) return HookResult.Continue;

        var weapon = ReadStringProperty(@event, "Weapon");
        if (string.IsNullOrWhiteSpace(weapon))
        {
            weapon = PlayerEquipment(player).ActiveWeapon;
        }

        QueueEvent("weapon_fire", new
        {
            round = _currentRound,
            steamId = player!.SteamID.ToString(),
            team = TeamName(player.TeamNum),
            weapon,
            isGrenade = IsGrenadeWeapon(weapon),
            mapName = SafeMapName()
        });
        return HookResult.Continue;
    }

    private void OnTick()
    {
        if (!ShouldPublishMatchTelemetry()) return;
        foreach (var player in Utilities.GetPlayers())
        {
            if (!IsRealPlayer(player)) continue;
            var steamId = player.SteamID;
            var previous = _previousButtonsBySteamId.TryGetValue(steamId, out var value) ? value : 0;
            var current = player.Buttons;
            var jumpWasPressed = (previous & PlayerButtons.Jump) != 0;
            var jumpIsPressed = (current & PlayerButtons.Jump) != 0;
            if (!jumpWasPressed && jumpIsPressed)
            {
                QueueEvent("player_jump", new
                {
                    round = _currentRound,
                    steamId = player.SteamID.ToString(),
                    team = TeamName(player.TeamNum),
                    mapName = SafeMapName()
                });
            }
            _previousButtonsBySteamId[steamId] = current;
        }
    }

    private void QueueCrouchSamples()
    {
        if (!ShouldPublishMatchTelemetry()) return;
        foreach (var player in Utilities.GetPlayers())
        {
            if (!IsRealPlayer(player)) continue;
            var buttons = player.Buttons;
            if ((buttons & PlayerButtons.Duck) == 0) continue;
            QueueEvent("player_crouch_sample", new
            {
                round = _currentRound,
                steamId = player.SteamID.ToString(),
                team = TeamName(player.TeamNum),
                seconds = 1.0,
                mapName = SafeMapName()
            });
        }
    }

    [GameEventHandler]
    public HookResult OnPlayerHurt(EventPlayerHurt @event, GameEventInfo info)
    {
        if (InChaosCarnival() || !ShouldPublishMatchTelemetry()) return HookResult.Continue;
        var victim = @event.Userid;
        var attacker = @event.Attacker;
        if (!IsRealPlayer(victim) || !IsRealPlayer(attacker)) return HookResult.Continue;
        if (attacker!.SteamID == victim!.SteamID) return HookResult.Continue;
        if (@event.DmgHealth <= 0) return HookResult.Continue;

        var victimSteamId = victim.SteamID.ToString();
        var victimPawn = victim.PlayerPawn?.Value;
        var victimMaxHealth = Math.Max(100, victimPawn?.MaxHealth ?? 100);
        var effectiveDamage = EffectiveHealthDamage(victimSteamId, @event.DmgHealth, @event.Health, victimMaxHealth);
        if (effectiveDamage <= 0) return HookResult.Continue;

        var attackerSteamId = attacker.SteamID.ToString();
        if (IsEnemySideKill(TeamName(attacker.TeamNum), TeamName(victim.TeamNum)))
        {
            EnsureLocalStats(attackerSteamId, SafePlayerName(attacker)).Damage += effectiveDamage;
        }

        QueueEvent("player_hurt", new
        {
            round = _currentRound,
            attackerSteamId,
            attackerTeam = TeamName(attacker.TeamNum),
            victimSteamId,
            victimTeam = TeamName(victim.TeamNum),
            damage = effectiveDamage,
            rawDamage = @event.DmgHealth,
            weapon = ReadStringProperty(@event, "Weapon"),
            health = @event.Health,
            maxHealth = victimMaxHealth,
            mapName = SafeMapName()
        });
        return HookResult.Continue;
    }

    [GameEventHandler]
    public HookResult OnPlayerBlind(EventPlayerBlind @event, GameEventInfo info)
    {
        if (InChaosCarnival() || !ShouldPublishMatchTelemetry()) return HookResult.Continue;
        var victim = @event.Userid;
        if (!IsRealPlayer(victim)) return HookResult.Continue;

        var attacker = ReadControllerProperty(@event, "Attacker");
        var duration = ReadFloatProperty(@event, "BlindDuration", "BlindTime", "Duration");
        if (duration <= 0) return HookResult.Continue;

        string? attackerSteamId = null;
        string? attackerTeam = null;
        if (IsRealPlayer(attacker))
        {
            attackerSteamId = attacker!.SteamID.ToString();
            attackerTeam = TeamName(attacker.TeamNum);
        }

        QueueEvent("player_blind", new
        {
            round = _currentRound,
            attackerSteamId,
            attackerTeam,
            victimSteamId = victim!.SteamID.ToString(),
            victimTeam = TeamName(victim.TeamNum),
            duration,
            mapName = SafeMapName()
        });
        return HookResult.Continue;
    }

    [GameEventHandler]
    public HookResult OnRoundEnd(EventRoundEnd @event, GameEventInfo info)
    {
        if (!ShouldPublishMatchTelemetry()) return HookResult.Continue;
        var winner = TeamName(@event.Winner);
        if (ObserveAuthoritativeRoundEnd(winner)) return HookResult.Continue;
        if (winner == "CT") _scoreCt++;
        else if (winner == "T") _scoreT++;

        QueueEvent("round_end", new
        {
            round = _currentRound,
            winner,
            scoreCT = _scoreCt,
            scoreT = _scoreT,
            mapName = SafeMapName(),
            players = BuildLivePlayers()
        });
        QueueSnapshot();
        return HookResult.Continue;
    }

    private object[] BuildLivePlayers()
    {
        var players = new List<object>();
        foreach (var player in Utilities.GetPlayers())
        {
            try
            {
                if (!IsRealPlayer(player)) continue;

                var steamId = player.SteamID.ToString();
                var playerName = SafePlayerName(player);
                var stats = EnsureLocalStats(steamId, playerName);
                var pawn = player.PlayerPawn?.Value;
                var health = Math.Max(0, pawn?.Health ?? 0);
                var maxHealth = Math.Max(100, pawn?.MaxHealth ?? 100);
                if (player.PawnIsAlive) _roundHealthBySteamId[steamId] = health;
                players.Add(new
                {
                    steamId,
                    name = playerName,
                    team = TeamName(player.TeamNum),
                    kills = stats.Kills,
                    deaths = stats.Deaths,
                    assists = stats.Assists,
                    damage = stats.Damage,
                    health,
                    maxHealth,
                    isAlive = player.PawnIsAlive
                });
            }
            catch (Exception ex)
            {
                Logger.LogDebug(ex, "Skipping invalid player while building live snapshot");
            }
        }

        return players.ToArray();
    }

    private int EffectiveHealthDamage(string victimSteamId, int rawDamage, int healthAfter, int maxHealth)
    {
        if (rawDamage <= 0) return 0;
        var safeHealthAfter = Math.Max(0, healthAfter);
        var hasKnownHealth = _roundHealthBySteamId.TryGetValue(victimSteamId, out var knownHealthBefore);
        var observedHealthBefore = safeHealthAfter + rawDamage;
        var safeMaxHealth = Math.Max(100, maxHealth);
        if (!hasKnownHealth)
        {
            knownHealthBefore = Math.Min(observedHealthBefore, safeMaxHealth);
        }
        else if (safeHealthAfter > 0 && observedHealthBefore > knownHealthBefore && observedHealthBefore <= safeMaxHealth)
        {
            knownHealthBefore = observedHealthBefore;
        }

        var effectiveDamage = Math.Min(rawDamage, Math.Max(0, knownHealthBefore - safeHealthAfter));
        _roundHealthBySteamId[victimSteamId] = safeHealthAfter;
        return effectiveDamage;
    }

    private void RefreshRoundHealthState()
    {
        _roundHealthBySteamId.Clear();
        foreach (var player in Utilities.GetPlayers())
        {
            try
            {
                if (!IsRealPlayer(player)) continue;
                var pawn = player.PlayerPawn?.Value;
                _roundHealthBySteamId[player.SteamID.ToString()] = Math.Max(0, pawn?.Health ?? 0);
            }
            catch (Exception ex)
            {
                Logger.LogDebug(ex, "Skipping invalid player while refreshing round health state");
            }
        }
    }

    private async Task SendHeartbeatAsync(CCSPlayerController? replyTo = null)
    {
        if (!ShouldProcessPluginContinuation(_isUnloading)) return;
        var localMatchActive = ObserveLocalMatchOnGameThread();
        var waitingMode = ObserveWaitingModeOnGameThread();
        var heartbeatRequest = _heartbeatResponseOrder.NextRequest();
        var gameModes = CaorenCupCoreAccess.TryGet()?.GameModes;
        var matchRuntimeEnabled = !localMatchActive && RuntimeOwnsMatch;
        var formalMatch = matchRuntimeEnabled ? _matchRuntimeBridge : null;
        var combatBatch = formalMatch?.ReadCombatBatch();
        try
        {
            var currentMap = SafeMapName();
            var response = await _http.PostAsJsonAsync("api/plugin/heartbeat", new
            {
                heartbeatInstanceId = _heartbeatInstanceId,
                heartbeatStartedAtTicks = _heartbeatStartedAtTicks,
                heartbeatSequence = heartbeatRequest.Sequence,
                mapName = currentMap,
                bindingCheckSteamIds = GetConnectedRealPlayerSteamIds().ToArray(),
                playerProfileProtocolVersion = 1,
                formalHostMatchId = Environment.GetEnvironmentVariable("CAOREN_FORMAL_MATCH_ID"),
                matchRuntimeProtocolVersion = _matchRuntimeBridge is null ? 0 : 1,
                abilitySyncProtocolVersion = CaorenCupAbilityAccess.TryGet() is null ? 0 : 1,
                matchController = _currentMatchController,
                matchRuntimeEnabled,
                matchRuntime = formalMatch?.HeartbeatSnapshot,
                matchRuntimeEvents = formalMatch?.Events.ToArray(),
                matchCombatBatch = combatBatch,
                demoSegments = formalMatch?.DemoSegments.ToArray(),
                matchRestorePoints = formalMatch?.RestorePoints.ToArray(),
                gameMode = GameModeBridgePolicy.ToHeartbeatState(gameModes?.State),
                serverActivity = GameModeBridgePolicy.ToServerActivity(gameModes?.State, waitingMode,
                    formalMatch?.ModeId ?? (formalMatch is null ? null : _runtimeModeId),
                    formalMatch?.RequiresAuthority == true ? formalMatch.Snapshot.Stage : null),
                availableGameModes = gameModes?.AvailableModes
                    .Where(mode => GameModeBridgePolicy.IsAdvertised(mode, currentMap))
                    .Select(mode => mode.Id).ToArray(),
            }, _jsonOptions);
            if (!ShouldProcessPluginContinuation(_isUnloading)) return;
            var text = await response.Content.ReadAsStringAsync();
            if (!ShouldProcessPluginContinuation(_isUnloading)) return;
            if (response.IsSuccessStatusCode)
            {
                var state = JsonSerializer.Deserialize<PluginHeartbeatResponse>(text, _jsonOptions);
                if (!ShouldProcessPluginContinuation(_isUnloading)) return;
                var disposition = await HeartbeatResponseProcessor.ProcessTransactionAsync(
                    state,
                    async () =>
                    {
                        var stateDisposition = HeartbeatResponseDisposition.Expired;
                        await GameThreadApplicationScheduler.ScheduleAsync(
                            GameThreadApplicationScheduler.HibernationSafeServerSchedule,
                            () =>
                            {
                                if (combatBatch is not null && state?.MatchId == combatBatch.MatchId)
                                    formalMatch?.AcknowledgeCombatBatch(combatBatch, state.MatchCombatThrough);
                                stateDisposition = ApplyHeartbeatStateOnGameThread(state, heartbeatRequest.Sequence);
                            });
                        return stateDisposition;
                    },
                    (heartbeatState, stateDisposition) =>
                        _heartbeatCommandTransactions.ProcessResponseAsync(
                            heartbeatState,
                            stateDisposition,
                            TryApplyAndAckPluginCommandAsync,
                            RejectAndAckPluginCommandAsync,
                            AckPluginCommandOnlyAsync,
                            heartbeatRequest.BarrierGeneration));
                if (!ShouldProcessPluginContinuation(_isUnloading)) return;
                await DrainDeferredHeartbeatCommandsAsync();
                if (!ShouldProcessPluginContinuation(_isUnloading)) return;
                if (disposition == HeartbeatResponseDisposition.Expired)
                {
                    LogDebug("Rejected expired heartbeat response seq={Sequence}.", heartbeatRequest.Sequence);
                }
                else if (disposition == HeartbeatResponseDisposition.Stale)
                {
                    LogDebug(
                        "Skipped match state from a stale or isolated heartbeat response seq={Sequence} MatchId={MatchId}.",
                        heartbeatRequest.Sequence,
                        state?.MatchId);
                }
                if (state?.PlayerProfiles is null) LogDebug("Heartbeat OK: {Text}", text);
                else LogDebug("Heartbeat OK: player profile response received.");
            }
            else
            {
                Logger.LogWarning("Heartbeat failed: {Status} {Body}", response.StatusCode, text);
            }
        }
        catch (Exception ex)
        {
            if (!ShouldProcessPluginContinuation(_isUnloading)) return;
            Logger.LogWarning(ex, "Heartbeat failed");
        }
    }

    private HeartbeatResponseDisposition ApplyHeartbeatStateOnGameThread(
        PluginHeartbeatResponse? state,
        long heartbeatRequestSequence)
    {
        if (!ShouldProcessPluginContinuation(_isUnloading))
        {
            return HeartbeatResponseDisposition.Expired;
        }

        var localMatchActive = ObserveLocalMatchOnGameThread();
        var waitingActive = ObserveWaitingModeOnGameThread() is "deathmatch" or "warmup";
        if (!_heartbeatResponseOrder.TryAccept(heartbeatRequestSequence))
        {
            return HeartbeatResponseDisposition.Expired;
        }

        // Personal key labels do not control the match. They must refresh even when a
        // locally started mode intentionally ignores the website's match projection.
        if (state?.PlayerProfiles?.SkillKeys is { } keys)
            RandomSkillKeyDirectory.Update(this, keys,
                Environment.TickCount64 + Math.Max(15_000L, (long)(_config.HeartbeatSeconds * 3_000)));
        else RandomSkillKeyDirectory.Clear(this);

        if (localMatchActive)
        {
            ApplyBindingStatus(state?.BindingStatus);
            return HeartbeatResponseDisposition.Stale;
        }

        if (!GameModeBridgePolicy.MatchesProviderHeartbeat(state, CaorenCupCoreAccess.TryGet()?.GameModes.State, waitingActive))
            return HeartbeatResponseDisposition.Stale;

        ApplyAcceptedHeartbeatStateOnGameThread(state);
        return HeartbeatResponseDisposition.Ready;
    }

    private void ApplyAcceptedHeartbeatStateOnGameThread(PluginHeartbeatResponse? state)
    {
        ApplyBindingStatus(state?.BindingStatus);
        var ownsHostedMatch = _matchRuntimeBridge?.RequiresAuthority == true;
        var localMatchLive = CaorenCupCoreAccess.TryGet()?.GameModes.State.Lifecycle == GameModeLifecycleState.Live;
        if (ownsHostedMatch && state?.MatchId != _matchRuntimeBridge!.Snapshot.MatchId) return;
        ApplyPlayerProfilesOnGameThread(state, ownsHostedMatch && localMatchLive);
        if (!ownsHostedMatch)
        {
            _webMatchRuntimeEnabled = state?.MatchRuntimeEnabled == true;
            _runtimeModeId = state?.GameModeId ?? "competitive";
            _currentMatchController = state?.MatchController ?? "matchzy";
        }
        _currentWebPhase = state?.Phase;
        _abilityModeRequired = state?.AbilityModeEnabled == true;
        _abilitySyncConfirmed = state?.AbilitySyncConfirmed == true;
        RecoverRuntime(state);
        var heartbeatMatchId = string.IsNullOrWhiteSpace(state?.MatchId) ? null : state.MatchId.Trim();
        if (_currentMatchId != heartbeatMatchId) { _pendingAbilitySyncDigests.Clear();_confirmedAbilityRuntimeIdentity=null;_lastAbilityRuntimeStartKey=null; }
        if (heartbeatMatchId != null && heartbeatMatchId != _currentMatchId)
        {
            _currentMatchId = heartbeatMatchId;
            if (!localMatchLive) _stats.Clear();
        }

        if (state != null && !localMatchLive && !RuntimeOwnsMatch)
        {
            _currentRound = Math.Max(0, state.CurrentRound);
            _scoreCt = Math.Max(0, state.ScoreCT);
            _scoreT = Math.Max(0, state.ScoreT);
        }
    }

    private bool TrackCoreMatchRound(ActiveGameModeState? mode)
    {
        if (mode is not { Lifecycle: GameModeLifecycleState.Live, MatchId: { } matchId })
            return false;
        var rules = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules").FirstOrDefault()?.GameRules;
        if (rules is not { WarmupPeriod: false }) return false;

        var round = rules.TotalRoundsPlayed + 1;
        if (_trackedCoreMatchId != matchId)
        {
            _trackedCoreMatchId = matchId;
            _trackedCoreRoundTimeline = mode.RoundTimeline;
            _coreRoundCheckpoints.Clear();
            ResetLiveMatchStats(0);
        }
        if (_trackedCoreRoundTimeline != mode.RoundTimeline)
        {
            _trackedCoreRoundTimeline = mode.RoundTimeline;
            if (_coreRoundCheckpoints.TryGetValue(round, out var checkpoint))
            {
                ApplyPlayerStats(checkpoint.Players);
                _scoreCt = checkpoint.ScoreCt;
                _scoreT = checkpoint.ScoreT;
            }
            else
            {
                Logger.LogWarning("No local stats checkpoint for match {MatchId}, round {Round}.", matchId, round);
            }

            foreach (var invalidated in _coreRoundCheckpoints.Keys.Where(number => number > round).ToArray())
                _coreRoundCheckpoints.Remove(invalidated);
        }

        _currentRound = round;
        if (!_coreRoundCheckpoints.ContainsKey(round))
            _coreRoundCheckpoints.Add(round, new CoreRoundCheckpoint(_scoreCt, _scoreT, CapturePlayerStats()));
        TryStartCoreDemo(mode);
        return true;
    }

    private void TryStartCoreDemo(ActiveGameModeState mode)
    {
        if (mode.ModeId is not { Length: > 0 } modeId || mode.MatchId is not { } matchId
            || (_demoAttemptedMatchId == matchId && _demoAttemptedTimeline == mode.RoundTimeline)
            || CaorenCupPracticeState.IsPracticeActive || CaorenCupMatchAuthority.IsOwnedOutsideCore)
            return;

        StopDemoRecordingIfNeeded();
        _demoAttemptedMatchId = matchId;
        _demoAttemptedTimeline = mode.RoundTimeline;
        if (ConVar<bool>.Find("tv_enable")?.Value != true)
        {
            Logger.LogWarning("Cannot start the Gamemode demo: GOTV must be enabled before loading the map (tv_enable 1).");
            return;
        }
        StartDemoRecording(modeId, matchId, mode.RoundTimeline + 1);
    }

    private void StartDemoRecording(string modeId, string matchId, long part)
    {
        var safeMode = new string(modeId.Where(char.IsLetterOrDigit).ToArray());
        if (safeMode.Length == 0) safeMode = "unknown";
        var matchPart = new string(matchId.Where(char.IsAsciiLetterOrDigit).Take(16).ToArray());
        var fileName = $"caorencup_{DateTime.Now:yyyyMMdd_HHmmss}_{safeMode}_{matchPart}_part{part:D2}";
        try
        {
            Directory.CreateDirectory(Path.Combine(Server.GameDirectory, "csgo", "demos", "caorencup"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logger.LogError(ex, "Cannot create the Gamemode demo directory.");
            return;
        }
        var recordName = $"demos/caorencup/{fileName}";
        Server.ExecuteCommand($"tv_record {recordName}");
        _demoRecording = true;
        _demoRecordingName = recordName;
        Logger.LogInformation("Requested GOTV demo recording: {DemoName}", recordName);
    }

    private void StopDemoRecording()
    {
        Server.ExecuteCommand("tv_stoprecord");
        Logger.LogInformation("Demo recording stopped: {DemoName}", _demoRecordingName ?? "unknown");
        _demoRecording = false;
        _demoRecordingName = null;
    }

    private async Task SendSnapshotAsync(CCSPlayerController? replyTo = null)
    {
        if (!ShouldProcessPluginContinuation(_isUnloading) || !ShouldPublishMatchTelemetry()) return;

        try
        {
            var response = await _http.PostAsJsonAsync("api/plugin/snapshot", new
            {
                matchId = _currentMatchId,
                mapName = SafeMapName(),
                scoreCT = _scoreCt,
                scoreT = _scoreT,
                currentRound = _currentRound,
                players = BuildLivePlayers()
            }, _jsonOptions);
            if (!ShouldProcessPluginContinuation(_isUnloading)) return;

            var text = await response.Content.ReadAsStringAsync();
            if (!ShouldProcessPluginContinuation(_isUnloading)) return;
            if (response.IsSuccessStatusCode)
            {
                LogDebug("Snapshot OK: {Text}", text);
            }
            else
            {
                Logger.LogWarning("Snapshot failed: {Status} {Body}", response.StatusCode, text);
            }
        }
        catch (Exception ex)
        {
            if (!ShouldProcessPluginContinuation(_isUnloading)) return;
            Logger.LogWarning(ex, "Snapshot failed");
        }
    }

    private async Task<bool> RefreshWebStateAsync()
    {
        if (!ShouldProcessPluginContinuation(_isUnloading)) return false;
        if (Interlocked.Exchange(ref _webStateRefreshInProgress, 1) == 1) return false;
        var stateGeneration = Volatile.Read(ref _webStateGeneration);
        try
        {
            var response = await _http.GetAsync("api/plugin/state");
            if (!ShouldProcessPluginContinuation(_isUnloading)) return false;
            var text = await response.Content.ReadAsStringAsync();
            if (!ShouldProcessPluginContinuation(_isUnloading)) return false;
            if (!response.IsSuccessStatusCode)
            {
                Logger.LogWarning("Plugin state refresh failed: {Status} {Body}", response.StatusCode, text);
                return false;
            }

            var state = JsonSerializer.Deserialize<PluginStateResponse>(text, _jsonOptions);
            if (state?.Success != true) return false;
            var lobbySteamIds = state.LobbySteamIds;
            if (lobbySteamIds == null) return false;
            var nextWebPlayers = new Dictionary<string, WebPlayerState>(StringComparer.Ordinal);
            if (state?.Players != null)
            {
                foreach (var webPlayer in state.Players)
                {
                    var steamId = NormalizeSteamId(webPlayer.SteamId);
                    if (!string.IsNullOrWhiteSpace(steamId)) nextWebPlayers[steamId] = webPlayer;
                }
            }
            var nextLobbySteamIds = lobbySteamIds
                .Select(NormalizeSteamId)
                .Where(steamId => !string.IsNullOrWhiteSpace(steamId))
                .ToHashSet(StringComparer.Ordinal);
            if (_isUnloading || stateGeneration != Volatile.Read(ref _webStateGeneration)) return false;
            lock (_webStateLock)
            {
                _webPlayersBySteamId.Clear();
                foreach (var pair in nextWebPlayers) _webPlayersBySteamId[pair.Key] = pair.Value;
                _lobbySteamIds.Clear();
                foreach (var steamId in nextLobbySteamIds) _lobbySteamIds.Add(steamId);
                _lastSuccessfulLobbyStateSync = DateTimeOffset.UtcNow;
                _hasSuccessfulLobbyStateSync = true;
            }
            return true;
        }
        catch (Exception ex)
        {
            if (!ShouldProcessPluginContinuation(_isUnloading)) return false;
            Logger.LogWarning(ex, "Plugin state refresh exception");
            return false;
        }
        finally
        {
            Interlocked.Exchange(ref _webStateRefreshInProgress, 0);
        }
    }

    private void StopDemoRecordingIfNeeded()
    {
        if (_demoRecording) StopDemoRecording();
    }

    private void OnMapStart(string _mapName)
    {
        CleanupAuthority("map changed");
        StopDemoRecordingIfNeeded();
        ClearLobbyReminderState();
        if (!_isUnloading)
        {
            MapStartLifecycleSchedule(() =>
            {
                if (_isUnloading) return;
                StartTeamAssignmentsSafetyTimer();
                _ = SendHeartbeatAsync();
            });
        }
        if (!_isUnloading) _ = RefreshWebStateAsync();
    }

    private void ClearLobbyReminderState()
    {
        Interlocked.Increment(ref _webStateGeneration);
        lock (_webStateLock)
        {
            _lobbySteamIds.Clear();
            _webPlayersBySteamId.Clear();
            _hasSuccessfulLobbyStateSync = false;
            _lastSuccessfulLobbyStateSync = default;
        }
    }

    private void ShowLobbyEntryReminders()
    {
        bool hasSuccessfulSync;
        DateTimeOffset lastSuccessfulSync;
        IReadOnlySet<string> lobbySteamIds;
        lock (_webStateLock)
        {
            hasSuccessfulSync = _hasSuccessfulLobbyStateSync;
            lastSuccessfulSync = _lastSuccessfulLobbyStateSync;
            lobbySteamIds = new HashSet<string>(_lobbySteamIds, StringComparer.Ordinal);
        }
        var now = DateTimeOffset.UtcNow;
        foreach (var player in Utilities.GetPlayers())
        {
            var isRealPlayer = IsRealPlayer(player);
            var steamId = isRealPlayer ? player.SteamID.ToString() : string.Empty;
            if (!LobbyReminderPolicy.ShouldRemind(
                _lobbyReminderMode == LobbyReminderMode.Remind,
                isRealPlayer,
                steamId,
                hasSuccessfulSync,
                lastSuccessfulSync,
                now,
                LobbyStateMaxAge,
                lobbySteamIds)) continue;
            ReplyToPlayer(player, "[草人杯] 请打开草台杯客户端，登录后加入本场比赛。");
        }
    }

    private async Task SendNoticeAsync(CCSPlayerController? caller, string target, string customMessage)
    {
        var refreshed = await RefreshWebStateAsync();
        if (!ShouldProcessPluginContinuation(_isUnloading)) return;
        if (!refreshed)
        {
            ReplyToPlayer(caller, "[草人杯] 无法读取比赛状态，/notice 未发送。");
            return;
        }

        var recipients = SelectNoticeRecipients(target, out var targetLabel);
        if (targetLabel == null)
        {
            ReplyToPlayer(caller, "[草人杯] 目标无效。可用：all / undercover / und / detective / det / task / nor");
            return;
        }

        if (recipients.Count == 0)
        {
            ReplyToPlayer(caller, $"[草人杯] 没有找到可提示的在线玩家：{targetLabel}。");
            return;
        }

        var message = string.IsNullOrWhiteSpace(customMessage) ? DefaultNoticeMessage(target) : customMessage.Trim();
        foreach (var recipient in recipients)
        {
            SendNoticeToPlayer(recipient, targetLabel, message);
        }

        ReplyToPlayer(caller, $"[草人杯] /notice 已发送给 {recipients.Count} 名在线玩家：{targetLabel}。");
        if (_lastNoticeMissingTargets.Count > 0)
        {
            ReplyToPlayer(caller, $"[草人杯] 这些玩家未绑定或不在线，未能提示：{string.Join("、", _lastNoticeMissingTargets.Select(p => p.Name))}");
        }
    }

    private List<CCSPlayerController> SelectNoticeRecipients(string target, out string? targetLabel)
    {
        _lastNoticeMissingTargets.Clear();
        targetLabel = target switch
        {
            "all" => "本场名单中的在线玩家",
            "undercover" or "und" => "卧底玩家",
            "detective" or "det" => "侦探玩家",
            "task" or "nor" => "未确认任务玩家",
            _ => null
        };

        if (targetLabel == null) return new List<CCSPlayerController>();

        List<WebPlayerState> webPlayers;
        lock (_webStateLock) webPlayers = _webPlayersBySteamId.Values.ToList();
        var matched = webPlayers.Where(p => target switch
        {
            "all" => true,
            "undercover" or "und" => string.Equals(p.GameRole, "Undercover", StringComparison.OrdinalIgnoreCase),
            "detective" or "det" => string.Equals(p.GameRole, "Detective", StringComparison.OrdinalIgnoreCase),
            "task" or "nor" => string.Equals(p.GameRole, "Undercover", StringComparison.OrdinalIgnoreCase) && !string.Equals(p.UndercoverTaskAckStage, "read", StringComparison.OrdinalIgnoreCase),
            _ => false
        }).ToList();

        var onlineBySteamId = Utilities.GetPlayers()
            .Where(IsRealPlayer)
            .GroupBy(p => NormalizeSteamId(p.SteamID.ToString()))
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var recipients = new List<CCSPlayerController>();
        foreach (var webPlayer in matched)
        {
            var steamId = NormalizeSteamId(webPlayer.SteamId);
            if (!string.IsNullOrWhiteSpace(steamId) && onlineBySteamId.TryGetValue(steamId, out var player))
            {
                recipients.Add(player);
            }
            else
            {
                _lastNoticeMissingTargets.Add(webPlayer);
            }
        }

        return recipients;
    }

    private static string DefaultNoticeMessage(string target) => target switch
    {
        "undercover" or "und" => "请打开草台杯客户端，查看并确认卧底任务。",
        "detective" or "det" => "请注意裁判提示，准备进行侦探相关流程。",
        "task" or "nor" => "你还没有确认卧底任务，请在草台杯客户端确认。",
        _ => "请打开草台杯客户端，查看裁判提示。"
    };

    private void SendNoticeToPlayer(CCSPlayerController player, string targetLabel, string message)
    {
        Server.NextFrame(() =>
        {
            if (!ShouldProcessPluginContinuation(_isUnloading)) return;
            if (!player.IsValid) return;
            CaorenCup.Contracts.CaorenCupChat.PrintToGroup([player],
                $"[重要提醒] {targetLabel}\n{message}");
            var audio = CaorenCup.Contracts.CaorenCupAudioAccess.Play("bridge.notice", [player]);
            if (!audio.Success) Console.WriteLine("[草人杯] " + audio.Message);
        });
    }

    private static string NormalizeSteamId(string? steamId) =>
        new string((steamId ?? string.Empty).Where(char.IsDigit).ToArray());

    private static bool IsEnemySideKill(string? attackerTeam, string? victimTeam) =>
        (attackerTeam == "CT" || attackerTeam == "T") &&
        (victimTeam == "CT" || victimTeam == "T") &&
        attackerTeam != victimTeam;

    private static bool IsSamePlayableSide(string? attackerTeam, string? victimTeam) =>
        (attackerTeam == "CT" || attackerTeam == "T") &&
        attackerTeam == victimTeam;

    private static bool InChaosCarnival() =>
        CaorenCupGameModeRegistry.Find("chaos") is IServiceProvider provider &&
        provider.GetService(typeof(Func<bool>)) is Func<bool> inCarnival && inCarnival();

    private bool ShouldPublishMatchTelemetry()
    {
        var coreMode = CaorenCupCoreAccess.TryGet()?.GameModes.State;
        return GameModeBridgePolicy.CanPublishMatchTelemetry(ObserveLocalMatchOnGameThread(), ObserveWaitingModeOnGameThread(),
            coreMode?.Lifecycle, _matchRuntimeBridge?.RequiresAuthority == true, coreMode?.ModeId);
    }

    private string? ObserveWaitingModeOnGameThread()
    {
        var waiting = CaorenCupCoreAccess.TryGet()?.GameModes.RunningWaitingMode?.Id;
        if (waiting == _observedWaitingMode) return waiting;
        _observedWaitingMode = waiting;
        _heartbeatResponseOrder.BeginBarrier();
        _previousButtonsBySteamId.Clear();
        return waiting;
    }

    private bool ObserveLocalMatchOnGameThread()
    {
        var active = CaorenCupCoreAccess.TryGet()?.GameModes.IsLocalMatchActive == true;
        if (!active) _webStartedInfectionMatchId = null;
        if (active == _observedLocalMatchActive) return active;

        // Only the transitions are cached. Core owns the window, including restoration.
        _observedLocalMatchActive = active;
        _heartbeatResponseOrder.BeginBarrier();
        if (active)
        {
            // Preserve buffered events already attributable to a web match. Do not carry
            // an unattributed batch (or a batch that could not be sent) over the boundary.
            if (_currentMatchId is not null) FlushTelemetryBatch();
            _telemetryBatch.Drain();
            _currentMatchId = null;
            ResetLiveMatchStats(0);
            _previousButtonsBySteamId.Clear();
        }
        return active;
    }

    private static bool ShouldProcessPluginContinuation(bool isUnloading) => !isUnloading;

    private void QueueEvent(string type, object payload)
    {
        if (!ShouldPublishMatchTelemetry()) return;
        if (_matchRuntimeBridge is { RequiresAuthority: true } formalMatch)
        {
            var snapshot = formalMatch.Snapshot;
            if (snapshot.CurrentRoundKey is not null && MatchRuntimeTelemetry.IsCombatEvent(type))
                formalMatch.RecordCombatEvent(type, MatchRuntimeTelemetry.AttachRoundIdentity(payload, snapshot, _jsonOptions));
            return;
        }

        if (PluginTelemetryPolicy.IsBatchable(type))
        {
            if (_telemetryBatch.TryAdd(type, payload)) return;
            FlushTelemetryBatch();
            if (_telemetryBatch.TryAdd(type, payload)) return;
            Logger.LogWarning("Telemetry batch is full; dropped newest event {Type}", type);
            return;
        }

        FlushTelemetryBatch();

        var message = PluginOutboundMessage.ForEvent(
            type,
            payload,
            _currentMatchId,
            Interlocked.Increment(ref _eventSequence),
            DateTimeOffset.UtcNow);

        if (!_outboundQueue.Writer.TryWrite(message) && ShouldLogEventFailure(type))
        {
            Logger.LogWarning("Failed to queue event {Type} seq={Sequence}", type, message.Sequence);
        }
    }

    private void FlushTelemetryBatch()
    {
        var events = _telemetryBatch.Drain();
        if (events.Count == 0) return;

        var message = PluginOutboundMessage.ForEventBatch(
            events,
            _currentMatchId,
            Interlocked.Increment(ref _eventSequence),
            DateTimeOffset.UtcNow);

        if (_outboundQueue.Writer.TryWrite(message)) return;
        var dropped = _telemetryBatch.RestoreOlder(events);
        Logger.LogWarning(
            "Outbound queue full; restored {Restored} telemetry events and dropped {Dropped} newest buffered events",
            events.Count - dropped,
            dropped);
    }

    private void QueueSnapshot()
    {
        if (!ShouldPublishMatchTelemetry()) return;

        var message = PluginOutboundMessage.ForSnapshot(new
        {
            matchId = _currentMatchId,
            mapName = SafeMapName(),
            scoreCT = _scoreCt,
            scoreT = _scoreT,
            currentRound = _currentRound,
            players = BuildLivePlayers()
        }, Interlocked.Increment(ref _eventSequence), DateTimeOffset.UtcNow);

        if (!_outboundQueue.Writer.TryWrite(message))
        {
            Logger.LogWarning("Failed to queue snapshot seq={Sequence}", message.Sequence);
        }
    }

    private async Task ProcessOutboundQueueAsync(CancellationToken cancellationToken)
    {
        await foreach (var message in _outboundQueue.Reader.ReadAllAsync(cancellationToken))
        {
            if (_isUnloading) break;
            try
            {
                if (message.Kind == PluginOutboundKind.Event)
                {
                    await PostEventAsync(message, cancellationToken);
                }
                else if (message.Kind == PluginOutboundKind.EventBatch)
                {
                    await PostEventBatchAsync(message, cancellationToken);
                }
                else
                {
                    await PostSnapshotAsync(message.Body, message.Sequence, cancellationToken);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "Outbound queue failed for {Kind} seq={Sequence}", message.Kind, message.Sequence);
            }
        }
    }

    private async Task PostEventAsync(PluginOutboundMessage message, CancellationToken cancellationToken)
    {
        if (!ShouldProcessPluginContinuation(_isUnloading)) return;
        var type = message.EventType ?? string.Empty;
        try
        {
            var response = await _http.PostAsJsonAsync("api/plugin/event", new
            {
                matchId = message.MatchId,
                type,
                eventSequence = message.Sequence,
                eventTimestampUtc = message.TimestampUtc,
                payload = message.Body
            }, _jsonOptions, cancellationToken);
            if (!ShouldProcessPluginContinuation(_isUnloading)) return;
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                if (!ShouldProcessPluginContinuation(_isUnloading)) return;
                if (ShouldLogEventFailure(type))
                {
                    Logger.LogWarning("Event {Type} seq={Sequence} rejected: {Status} {Body}", type, message.Sequence, response.StatusCode, body);
                }
            }
            else
            {
                if (!string.Equals(type, "player_hurt", StringComparison.OrdinalIgnoreCase))
                {
                    LogDebug("Event {Type} seq={Sequence} posted", type, message.Sequence);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (!ShouldProcessPluginContinuation(_isUnloading)) return;
            if (ShouldLogEventFailure(type))
            {
                Logger.LogWarning(ex, "Failed to post event {Type} seq={Sequence}", type, message.Sequence);
            }
        }
    }

    private async Task PostEventBatchAsync(PluginOutboundMessage message, CancellationToken cancellationToken)
    {
        if (!ShouldProcessPluginContinuation(_isUnloading)) return;
        try
        {
            var response = await _http.PostAsJsonAsync("api/plugin/events", new
            {
                matchId = message.MatchId,
                eventSequence = message.Sequence,
                eventTimestampUtc = message.TimestampUtc,
                events = message.Body
            }, _jsonOptions, cancellationToken);
            if (!ShouldProcessPluginContinuation(_isUnloading)) return;
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                Logger.LogWarning(
                    "Telemetry batch seq={Sequence} rejected: {Status} {Body}",
                    message.Sequence,
                    response.StatusCode,
                    body);
            }
            else
            {
                LogDebug("Telemetry batch seq={Sequence} posted", message.Sequence);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (!ShouldProcessPluginContinuation(_isUnloading)) return;
            Logger.LogWarning(ex, "Failed to post telemetry batch seq={Sequence}", message.Sequence);
        }
    }

    private async Task PostSnapshotAsync(object body, long sequence, CancellationToken cancellationToken)
    {
        if (!ShouldProcessPluginContinuation(_isUnloading)) return;
        try
        {
            var response = await _http.PostAsJsonAsync("api/plugin/snapshot", body, _jsonOptions, cancellationToken);
            if (!ShouldProcessPluginContinuation(_isUnloading)) return;

            var text = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!ShouldProcessPluginContinuation(_isUnloading)) return;
            if (response.IsSuccessStatusCode)
            {
                LogDebug("Snapshot seq={Sequence} OK: {Text}", sequence, text);
            }
            else
            {
                Logger.LogWarning("Snapshot seq={Sequence} failed: {Status} {Body}", sequence, response.StatusCode, text);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (!ShouldProcessPluginContinuation(_isUnloading)) return;
            Logger.LogWarning(ex, "Snapshot seq={Sequence} failed", sequence);
        }
    }

    private bool ShouldLogEventFailure(string type)
    {
        if (!string.Equals(type, "player_hurt", StringComparison.OrdinalIgnoreCase)) return true;
        var now = DateTime.UtcNow;
        if (now - _lastPlayerHurtWarningUtc < TimeSpan.FromSeconds(10)) return false;
        _lastPlayerHurtWarningUtc = now;
        return true;
    }

    private async Task<PluginCommandExecutionResult> TryApplyAndAckPluginCommandAsync(
        HeartbeatPluginCommand heartbeatCommand)
    {
        var command = heartbeatCommand.Command;
        if (!ShouldProcessPluginContinuation(_isUnloading))
        {
            return PluginCommandExecutionResult.Deferred;
        }
        if (string.IsNullOrWhiteSpace(command.Id) || string.IsNullOrWhiteSpace(command.Type))
        {
            return PluginCommandExecutionResult.Completed;
        }

        try
        {
            var disposition = await SchedulePluginCommandOnGameThreadAsync(heartbeatCommand,
                GameThreadApplicationScheduler.HibernationSafeServerSchedule, SafeMapName);

            if (disposition == PluginCommandTransactionDisposition.Deferred)
            {
                return PluginCommandExecutionResult.Deferred;
            }

            if (disposition == PluginCommandTransactionDisposition.Rejected)
            {
                if (command.Type.StartsWith("GAME_MODE_", StringComparison.OrdinalIgnoreCase))
                    command.ModeResult = GameModeResult.Fail("本地比赛进行中，不能远程操作。");
                Logger.LogWarning(
                    "Rejected queued web command: {Type} ({Reason})",
                    command.Type,
                    WebCommandGameThreadDispatcher.IsRetiredCommand(command) ? "retired duel command" : "local match active");
            }

            if (!ShouldProcessPluginContinuation(_isUnloading))
            {
                return PluginCommandExecutionResult.FinalizedAwaitingAck;
            }

            return await AckCommandAsync(command)
                ? PluginCommandExecutionResult.Completed
                : PluginCommandExecutionResult.FinalizedAwaitingAck;
        }
        catch (Exception ex)
        {
            if (ShouldProcessPluginContinuation(_isUnloading))
            {
                Logger.LogWarning(
                    ex,
                    "Failed to apply queued web command; it remains deferred without ACK: {Type}",
                    command.Type);
            }
            return PluginCommandExecutionResult.Deferred;
        }
    }

    private async Task<bool> RejectAndAckPluginCommandAsync(PluginCommand command)
    {
        if (!ShouldProcessPluginContinuation(_isUnloading)) return false;
        if (string.IsNullOrWhiteSpace(command.Id) || string.IsNullOrWhiteSpace(command.Type)) return true;

        Logger.LogWarning(
            "Rejected match-control command from an expired or stale heartbeat response: {Type}",
            command.Type);
        return await AckCommandAsync(command);
    }

    private Task<bool> AckPluginCommandOnlyAsync(PluginCommand command) =>
        string.IsNullOrWhiteSpace(command.Id)
            ? Task.FromResult(true)
            : AckCommandAsync(command);

    private Task DrainDeferredHeartbeatCommandsAsync() =>
        _heartbeatCommandTransactions.DrainAsync(
            () => ShouldProcessPluginContinuation(_isUnloading),
            TryApplyAndAckPluginCommandAsync,
            AckPluginCommandOnlyAsync);

    internal Task<PluginCommandTransactionDisposition> SchedulePluginCommandOnGameThreadAsync(
        HeartbeatPluginCommand heartbeatCommand, Action<Action> schedule, Func<string> readCurrentMap) =>
        WebCommandGameThreadDispatcher.ScheduleTransactionAsync(
            schedule, heartbeatCommand.Command, ObserveLocalMatchOnGameThread,
            _ => ApplyPluginCommandOnGameThreadAsync(heartbeatCommand, readCurrentMap),
            () => GameModeBridgePolicy.CanStopWebStartedInfection(
                CaorenCupCoreAccess.TryGet()?.GameModes, _webStartedInfectionMatchId));

    private Task<bool> ApplyPluginCommandOnGameThreadAsync(
        HeartbeatPluginCommand heartbeatCommand, Func<string> readCurrentMap)
    {
        if (!ShouldProcessPluginContinuation(_isUnloading)) return Task.FromResult(false);
        var command = heartbeatCommand.Command;
        if (WebCommandGameThreadDispatcher.IsBlockedByCaorenRuntime(command, CaorenCupMatchAuthority.IsOwned))
            return Task.FromResult(true);
        if (!IsHeartbeatCommandSourceCurrent(heartbeatCommand))
        {
            if (command.Type?.StartsWith("GAME_MODE_", StringComparison.OrdinalIgnoreCase) == true)
                command.ModeResult = GameModeResult.Fail("服务器状态已变化，请刷新后重试。");
            Logger.LogWarning(
                "Rejected queued web command because its heartbeat source is no longer current: " +
                "{Type} MatchId={MatchId} Generation={Generation}",
                command.Type,
                heartbeatCommand.HeartbeatMatchId,
                heartbeatCommand.BarrierGeneration);
            return Task.FromResult(true);
        }

        if (string.Equals(command.Type, "RESET_LIVE_MATCH_STATS", StringComparison.OrdinalIgnoreCase))
        {
            if (CaorenCupCoreAccess.TryGet()?.GameModes.State.ModeId == "random")
            {
                Logger.LogWarning("Rejected web stats reset while Random owns the formal round counter.");
                return Task.FromResult(true);
            }
            var currentRound = 1;
            if (command.Payload.ValueKind == JsonValueKind.Object &&
                command.Payload.TryGetProperty("currentRound", out var currentRoundElement) &&
                currentRoundElement.TryGetInt32(out var parsedRound))
            {
                currentRound = Math.Max(0, parsedRound);
            }

            ResetLiveMatchStats(currentRound);
            Logger.LogInformation("CaorenCup official stats reset. Current round is now {Round}.", _currentRound);
            _ = SendSnapshotAsync();
        }
        else if (string.Equals(command.Type, "EXECUTE_SERVER_COMMAND", StringComparison.OrdinalIgnoreCase))
        {
            if (command.Payload.ValueKind != JsonValueKind.Object ||
                !command.Payload.TryGetProperty("command", out var serverCommandElement) ||
                serverCommandElement.ValueKind != JsonValueKind.String)
            {
                Logger.LogWarning("EXECUTE_SERVER_COMMAND missing payload.command");
                return Task.FromResult(true);
            }

            var serverCommand = serverCommandElement.GetString()?.Trim() ?? string.Empty;
            var label = serverCommand;
            if (command.Payload.TryGetProperty("label", out var labelElement))
            {
                label = labelElement.GetString()?.Trim() ?? serverCommand;
            }

            var delaySeconds = ReadPayloadInt(command.Payload, "delaySeconds", 0);
            return ExecuteAllowedServerCommandAsync(
                serverCommand,
                label,
                heartbeatCommand,
                delaySeconds);
        }
        else if (string.Equals(command.Type, "APPLY_TEAM_ASSIGNMENTS", StringComparison.OrdinalIgnoreCase))
        {
            ApplyTeamAssignments(command.Payload);
        }
        else if (string.Equals(command.Type, "CLEAR_TEAM_ASSIGNMENTS", StringComparison.OrdinalIgnoreCase))
        {
            ClearTeamAssignments();
        }
        else if (string.Equals(command.Type, AbilitySyncProtocol.WebCommandType, StringComparison.OrdinalIgnoreCase))
        {
            return ApplyAbilitySyncCommandAsync(heartbeatCommand);
        }
        else if (string.Equals(command.Type, AbilityRuntimeProtocol.WebCommandType, StringComparison.OrdinalIgnoreCase))
        {
            var internalCommand = AbilityRuntimeProtocol.BuildInternalCommand(command);
            Server.ExecuteCommand($"{internalCommand.Name} {internalCommand.Argument}");
        }
        else if (string.Equals(command.Type, "ABILITY_SYNC_CLEAR", StringComparison.OrdinalIgnoreCase))
        {
            ResetEntertainmentAbilitySyncState(null);
        }
        else if (string.Equals(command.Type, FormalMatchRuntime.WebCommandType, StringComparison.OrdinalIgnoreCase))
        {
            ApplyRuntimeWebCommand(command);
        }
        else if (command.Type?.StartsWith("GAME_MODE_", StringComparison.OrdinalIgnoreCase) == true)
        {
            command.ModeResult = ApplyGameModeCommand(command, readCurrentMap);
        }
        else
        {
            Logger.LogWarning("Unknown CaorenCup plugin command: {Type}", command.Type);
        }

        return Task.FromResult(true);
    }

    private GameModeResult ApplyGameModeCommand(PluginCommand command, Func<string> readCurrentMap)
    {
        if (command.Payload.ValueKind != JsonValueKind.Object)
        {
            Logger.LogWarning("Game mode command payload is not an object: {Type}", command.Type);
            return GameModeResult.Fail("模式参数格式错误。");
        }

        var modeId = command.Payload.TryGetProperty("modeId", out var mode) && mode.ValueKind == JsonValueKind.String
            ? mode.GetString()?.Trim().ToLowerInvariant() ?? string.Empty : string.Empty;
        var overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (command.Payload.TryGetProperty("cvarOverrides", out var values))
        {
            if (values.ValueKind != JsonValueKind.Object) return GameModeResult.Fail("模式参数格式错误。");
            foreach (var item in values.EnumerateObject())
            {
                if (item.Value.ValueKind != JsonValueKind.String || !overrides.TryAdd(item.Name, item.Value.GetString() ?? string.Empty))
                    return GameModeResult.Fail("模式参数格式错误。");
            }
        }
        int? warmupSeconds = null;
        if (command.Payload.TryGetProperty("warmupSeconds", out var seconds))
        {
            if (seconds.ValueKind != JsonValueKind.Number || !seconds.TryGetInt32(out var value)) return GameModeResult.Fail("模式参数格式错误。");
            warmupSeconds = value;
        }
        var mapName = command.Payload.TryGetProperty("mapName", out var map) && map.ValueKind == JsonValueKind.String
            ? map.GetString() : null;
        var result = GameModeBridgePolicy.Apply(CaorenCupCoreAccess.TryGet()?.GameModes,
            command.Type?.ToUpperInvariant() ?? string.Empty, modeId, overrides, ref _webStartedInfectionMatchId,
            warmupSeconds, mapName, readCurrentMap());
        if (!result.Success) Logger.LogWarning("Rejected game mode command: {Reason}", result.Message);
        return result;
    }

    private void ApplyTeamAssignments(JsonElement payload)
    {
        if (!ShouldProcessPluginContinuation(_isUnloading)) return;
        if (ObserveLocalMatchOnGameThread())
        {
            Logger.LogWarning("Rejected APPLY_TEAM_ASSIGNMENTS because a local match is active.");
            return;
        }

        if (payload.ValueKind != JsonValueKind.Object ||
            !payload.TryGetProperty("assignments", out var assignmentsElement) ||
            assignmentsElement.ValueKind != JsonValueKind.Array)
        {
            Logger.LogWarning("APPLY_TEAM_ASSIGNMENTS missing payload.assignments");
            return;
        }

        var nextAssignments = new Dictionary<string, CsTeam>(StringComparer.Ordinal);
        foreach (var item in assignmentsElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var steamId = item.TryGetProperty("steamId", out var steamIdElement)
                ? steamIdElement.GetString()?.Trim()
                : string.Empty;
            var side = item.TryGetProperty("side", out var sideElement)
                ? sideElement.GetString()?.Trim()
                : string.Empty;
            var team = ParseTeam(side);
            if (string.IsNullOrWhiteSpace(steamId) || team == null) continue;
            nextAssignments[steamId] = team.Value;
        }

        _teamAssignments.Clear();
        foreach (var assignment in nextAssignments)
        {
            _teamAssignments[assignment.Key] = assignment.Value;
        }

        _teamLockEnabled = payload.TryGetProperty("lockTeams", out var lockElement)
            ? lockElement.ValueKind != JsonValueKind.False
            : true;
        _teamAssignmentsValidFromRound = ReadPayloadInt(payload, "validFromRound", 0);
        _teamAssignmentsValidUntilRound = ReadPayloadInt(payload, "validUntilRound", 0);

        Logger.LogInformation(
            "Applied {Count} CaorenCup team assignments. Lock={Lock} ValidFromRound={FromRound} ValidUntilRound={UntilRound}",
            _teamAssignments.Count,
            _teamLockEnabled,
            _teamAssignmentsValidFromRound,
            _teamAssignmentsValidUntilRound);
        Server.NextFrame(() =>
        {
            if (_isUnloading) return;
            EnforceTeamAssignments();
            PrintToAllPlayers($"强制分队已同步：{_teamAssignments.Count} 名玩家。");
        });
    }

    private void ClearTeamAssignments()
    {
        if (!ShouldProcessPluginContinuation(_isUnloading)) return;
        if (ObserveLocalMatchOnGameThread())
        {
            Logger.LogWarning("Rejected CLEAR_TEAM_ASSIGNMENTS because a local match is active.");
            return;
        }

        _teamAssignments.Clear();
        _teamAssignmentBypass.Clear();
        _teamLockEnabled = false;
        _teamAssignmentsValidFromRound = 0;
        _teamAssignmentsValidUntilRound = 0;
        Logger.LogInformation("Cleared CaorenCup team assignments.");
        Server.NextFrame(() =>
        {
            if (_isUnloading) return;
            PrintToAllPlayers("强制分队已解除。");
        });
    }

    private void EnforceTeamAssignments()
    {
        if (!_teamLockEnabled || _teamAssignments.Count == 0) return;
        if (!IsTeamAssignmentActiveForCurrentRound()) return;

        foreach (var player in Utilities.GetPlayers().Where(IsRealPlayer))
        {
            if (IsBindingAdmissionRequired(player)) continue;
            var steamId = player.SteamID.ToString();
            if (!_teamAssignments.TryGetValue(steamId, out var targetTeam)) continue;

            if (player.Team == targetTeam || player.TeamNum == (int)targetTeam) continue;

            try
            {
                _teamAssignmentBypass.Add(steamId);
                player.ChangeTeam(targetTeam);
                CaorenCupChat.PrintToChat(player, $"已按分队设置将你调整到 {TeamLabel(targetTeam)}。");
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
        if (!IsRealPlayer(player)) return HookResult.Continue;
        if (IsBindingAdmissionRequired(player!))
        {
            // Spectator requests still work. Every path into T or CT is gated on the server.
            if (command.ArgCount > 1 && command.GetArg(1) == "1") return HookResult.Continue;
            return HookResult.Handled;
        }
        if (!_teamLockEnabled) return HookResult.Continue;

        var steamId = player!.SteamID.ToString();
        if (_teamAssignmentBypass.Contains(steamId)) return HookResult.Continue;

        if (!IsTeamAssignmentActiveForCurrentRound()) return HookResult.Continue;
        if (!_teamAssignments.TryGetValue(steamId, out var targetTeam)) return HookResult.Continue;

        CaorenCupChat.PrintToChat(player, $"本局已按分队设置锁定，不能自行换边。你应在 {TeamLabel(targetTeam)}。");
        if (player.Team != targetTeam && player.TeamNum != (int)targetTeam)
        {
            Server.NextFrame(EnforceTeamAssignments);
        }

        return HookResult.Handled;
    }

    private static CsTeam? ParseTeam(string? side)
    {
        return side?.Trim().ToUpperInvariant() switch
        {
            "CT" => CsTeam.CounterTerrorist,
            "T" => CsTeam.Terrorist,
            _ => null
        };
    }

    private bool IsTeamAssignmentActiveForCurrentRound()
    {
        if (ObserveLocalMatchOnGameThread()) return false;
        var effectiveRound = GetEffectiveTeamAssignmentRound();
        if (_teamAssignmentsValidFromRound > 0 && effectiveRound < _teamAssignmentsValidFromRound) return false;
        if (_teamAssignmentsValidUntilRound > 0 && effectiveRound > _teamAssignmentsValidUntilRound) return false;
        return true;
    }

    private int GetEffectiveTeamAssignmentRound()
    {
        var nextRoundByScore = Math.Max(0, _scoreCt + _scoreT) + 1;
        return Math.Max(_currentRound, nextRoundByScore);
    }

    private static int ReadPayloadInt(JsonElement payload, string propertyName, int fallback)
    {
        if (payload.ValueKind != JsonValueKind.Object ||
            !payload.TryGetProperty(propertyName, out var element) ||
            !element.TryGetInt32(out var value))
        {
            return fallback;
        }

        return Math.Max(0, value);
    }

    private static string TeamLabel(CsTeam team)
    {
        return team == CsTeam.CounterTerrorist ? "CT" : team == CsTeam.Terrorist ? "T" : team.ToString();
    }

    private Task<bool> ExecuteAllowedServerCommandAsync(
        string serverCommand,
        string label,
        HeartbeatPluginCommand heartbeatCommand,
        int delaySeconds = 0)
    {
        if (!ShouldProcessPluginContinuation(_isUnloading)) return Task.FromResult(false);
        if (!IsHeartbeatCommandSourceCurrent(heartbeatCommand))
        {
            Logger.LogWarning(
                "Rejected web command because its heartbeat source is no longer current: " +
                "{Command} MatchId={MatchId} Generation={Generation}",
                serverCommand,
                heartbeatCommand.HeartbeatMatchId,
                heartbeatCommand.BarrierGeneration);
            return Task.FromResult(true);
        }

        if (string.IsNullOrWhiteSpace(serverCommand))
        {
            Logger.LogWarning("Rejected empty web command from CaorenCup command center.");
            return Task.FromResult(true);
        }

        if (!BridgeServerCommandPolicy.IsAllowed(serverCommand))
        {
            Logger.LogWarning("Rejected unsupported web command or arguments.");
            return Task.FromResult(true);
        }

        bool ExecuteNow()
        {
            if (!ShouldProcessPluginContinuation(_isUnloading)) return false;
            if (!IsHeartbeatCommandSourceCurrent(heartbeatCommand))
            {
                Logger.LogWarning(
                    "Rejected delayed web command because its heartbeat source is no longer current: " +
                    "{Command} MatchId={MatchId} Generation={Generation}",
                    serverCommand,
                    heartbeatCommand.HeartbeatMatchId,
                    heartbeatCommand.BarrierGeneration);
                return true;
            }

            var executed = WebCommandGameThreadDispatcher.TryExecuteServerCommand(
                serverCommand,
                ObserveLocalMatchOnGameThread,
                () =>
                {
                    Logger.LogInformation("Executing CaorenCup web command: {Command}", serverCommand);
                    Server.ExecuteCommand(serverCommand);
                    if (!BridgeServerCommandPolicy.ShouldBroadcast(serverCommand)) return;
                    try
                    {
                        PrintToAllPlayers($"服务器修改请求已下发：{label}");
                    }
                    catch (Exception ex)
                    {
                        Logger.LogWarning(ex, "Failed to announce executed CaorenCup web command: {Command}", serverCommand);
                    }
                });
            if (!executed)
            {
                Logger.LogWarning(
                    "Rejected web match-control command at execution time because a local match is active: {Command}",
                    serverCommand);
            }

            return true; // A rejected request is final, not deferred for replay.
        }

        if (delaySeconds > 0)
        {
            return WebCommandGameThreadDispatcher.ScheduleDelayedExecution(
                callback => AddTimer(delaySeconds, callback),
                ExecuteNow);
        }

        return Task.FromResult(ExecuteNow());
    }

    private bool IsHeartbeatCommandSourceCurrent(HeartbeatPluginCommand heartbeatCommand)
    {
        ObserveLocalMatchOnGameThread();
        ObserveWaitingModeOnGameThread();
        return _heartbeatResponseOrder.IsCurrentGeneration(heartbeatCommand.BarrierGeneration);
    }

    private void ResetLiveMatchStats(int currentRound)
    {
        _stats.Clear();
        _roundHealthBySteamId.Clear();
        _currentRound = Math.Max(0, currentRound);
        _scoreCt = 0;
        _scoreT = 0;
    }

    private async Task<bool> AckCommandAsync(PluginCommand command)
    {
        var commandId = command.Id;
        if (!ShouldProcessPluginContinuation(_isUnloading)) return false;
        try
        {
            var response = await _http.PostAsJsonAsync("api/plugin/command-ack", new { commandId, modeResult = command.ModeResult }, _jsonOptions);
            if (!ShouldProcessPluginContinuation(_isUnloading)) return false;
            if (IsTerminalCommandAckStatus(response.StatusCode))
            {
                if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    LogDebug(
                        "Command ack target was already absent and is treated as complete: {CommandId}",
                        commandId);
                }
                return true;
            }

            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync();
                if (!ShouldProcessPluginContinuation(_isUnloading)) return false;
                Logger.LogWarning("Command ack rejected: {Status} {Body}", response.StatusCode, body);
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            if (ShouldProcessPluginContinuation(_isUnloading))
            {
                Logger.LogWarning(ex, "Command ack exception");
            }
            return false;
        }
    }

    private static bool IsTerminalCommandAckStatus(System.Net.HttpStatusCode statusCode) =>
        statusCode == System.Net.HttpStatusCode.NotFound ||
        (int)statusCode is >= 200 and <= 299;

    private LocalPlayerStats EnsureLocalStats(string steamId, string name)
    {
        if (!_stats.TryGetValue(steamId, out var stats))
        {
            stats = new LocalPlayerStats { Name = name };
            _stats[steamId] = stats;
        }
        else if (!string.IsNullOrWhiteSpace(name))
        {
            stats.Name = name;
        }
        return stats;
    }

    private static string SafePlayerName(CCSPlayerController? player)
    {
        if (player == null) return string.Empty;
        try
        {
            return player.PlayerName ?? string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static bool IsRealPlayer(CCSPlayerController? player)
    {
        try
        {
            return player is { IsValid: true, IsBot: false, IsHLTV: false };
        }
        catch
        {
            return false;
        }
    }

    private static string? TeamName(int teamNum)
    {
        return (CsTeam)teamNum switch
        {
            CsTeam.CounterTerrorist => "CT",
            CsTeam.Terrorist => "T",
            _ => null
        };
    }

    private string SafeMapName()
    {
        try { return Server.MapName ?? string.Empty; }
        catch { return string.Empty; }
    }

    private static CCSPlayerController? ReadControllerProperty(object source, params string[] names)
    {
        foreach (var name in names)
        {
            try
            {
                var value = source.GetType().GetProperty(name)?.GetValue(source);
                if (value is CCSPlayerController controller) return controller;
            }
            catch { }
        }
        return null;
    }

    private static float ReadFloatProperty(object source, params string[] names)
    {
        foreach (var name in names)
        {
            try
            {
                var value = source.GetType().GetProperty(name)?.GetValue(source);
                if (value == null) continue;
                return Convert.ToSingle(value);
            }
            catch { }
        }
        return 0f;
    }

    private static string ReadStringProperty(object source, params string[] names)
    {
        foreach (var name in names)
        {
            try
            {
                var value = source.GetType().GetProperty(name)?.GetValue(source);
                if (value != null) return value.ToString() ?? string.Empty;
            }
            catch { }
        }
        return string.Empty;
    }

    private static double PlayerHorizontalSpeed(CCSPlayerController? player)
    {
        try
        {
            var pawn = player?.PlayerPawn?.Value;
            if (pawn == null) return 0;
            dynamic dynPawn = pawn;
            var velocity = dynPawn.AbsVelocity;
            var x = Convert.ToDouble(velocity.X);
            var y = Convert.ToDouble(velocity.Y);
            return Math.Sqrt(x * x + y * y);
        }
        catch
        {
            return 0;
        }
    }

    private static bool IsKnifeWeapon(string? weaponName)
    {
        if (string.IsNullOrWhiteSpace(weaponName)) return false;
        var weapon = weaponName.ToLowerInvariant();
        return weapon.Contains("knife") || weapon.Contains("bayonet");
    }

    private static bool IsGrenadeWeapon(string? weaponName)
    {
        if (string.IsNullOrWhiteSpace(weaponName)) return false;
        var weapon = weaponName.ToLowerInvariant();
        return weapon.Contains("flashbang")
            || weapon.Contains("hegrenade")
            || weapon.Contains("smokegrenade")
            || weapon.Contains("molotov")
            || weapon.Contains("incgrenade")
            || weapon.Contains("decoy");
    }

    private static int CountGrenades(IEnumerable<string> weapons)
    {
        var count = 0;
        foreach (var weapon in weapons)
        {
            if (IsGrenadeWeapon(weapon)) count++;
        }
        return count;
    }

    internal static string StripChatTag(string message) =>
        message.Replace("[草人杯 Notice]", "Notice", StringComparison.Ordinal)
            .Replace("[草人杯]", string.Empty, StringComparison.Ordinal)
            .Trim();

    internal static string FormatPrivateChatMessage(string message) =>
        CaorenCupChat.FormatPrivateMessage(StripChatTag(message));

    internal static string FormatGlobalChatMessage(string message) =>
        CaorenCupChat.FormatGlobalMessage(StripChatTag(message));

    private static void PrintToAllPlayers(string message) =>
        CaorenCupChat.PrintToChatAll(StripChatTag(message));

    private void ReplyToPlayer(CCSPlayerController? player, string message)
    {
        if (player == null) { CaorenCupChat.PrintToConsole(message); return; }
        Server.NextFrame(() =>
        {
            if (!ShouldProcessPluginContinuation(_isUnloading)) return;
            try
            {
                if (player.IsValid) CaorenCupChat.PrintToChat(player, StripChatTag(message));
            }
            catch (Exception ex)
            {
                Logger.LogDebug(ex, "Failed to print chat message to player");
            }
        });
    }

    private void ShowGameBindCodeNotice(CCSPlayerController player, string steamId, string purpose, string code, int seconds)
    {
        // Check the recipient on the game thread, after the HTTP request has completed.
        Server.NextFrame(() =>
        {
            if (!ShouldProcessPluginContinuation(_isUnloading) || !IsRealPlayer(player) ||
                player.SteamID.ToString() != steamId) return;
            var usage = purpose == "login" ? "登录码" : "个人资料绑定码";
            var time = seconds < 60 ? $"{seconds} 秒" : $"{seconds / 60} 分钟";
            CaorenCupChat.PrintToChat(player, $"{usage}：{code}（{time}内有效，仅限本人使用）");
            CaorenCupChat.PrintToChat(player, purpose == "login"
                ? "在「游戏码登录」中输入此码。请勿将验证码发给他人。"
                : "在已登录账号的「个人资料」中输入此码，绑定当前 Steam。");
        });
    }

    private static string ExtractErrorMessage(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return "服务器没有返回错误信息";
        try
        {
            var result = JsonSerializer.Deserialize<PluginApiResponse>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            if (!string.IsNullOrWhiteSpace(result?.Error)) return result.Error!;
        }
        catch { }
        return body.Length > 120 ? body[..120] + "..." : body;
    }

    private void LogDebug(string message, params object?[] args)
    {
        if (_config.EnableDebugLog) Logger.LogInformation(message, args);
    }
}

public sealed class CaorenConfig
{
    public bool CaorenMatchRuntimeEnabled { get; set; } = false;
    public string CommandCenterBaseUrl { get; set; } = "http://127.0.0.1:3000";
    public string PublicWebsiteUrl { get; set; } = "";
    public string PluginToken { get; set; } = "CHANGE_ME_PLUGIN_TOKEN";
    public float HeartbeatSeconds { get; set; } = 3;
    public bool EnableDebugLog { get; set; } = false;
}

public sealed class LocalPlayerStats
{
    public string Name { get; set; } = string.Empty;
    public int Kills { get; set; }
    public int Deaths { get; set; }
    public int Assists { get; set; }
    public int Damage { get; set; }
}

public sealed class PluginApiResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }

    [JsonPropertyName("playerId")]
    public string? PlayerId { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("steamId")]
    public string? SteamId { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }
}

public sealed class PluginStateResponse
{
    [JsonPropertyName("success")]
    public bool Success { get; set; }

    [JsonPropertyName("generatedAt")]
    public long GeneratedAt { get; set; }

    [JsonPropertyName("lobbySteamIds")]
    public List<string>? LobbySteamIds { get; set; }

    [JsonPropertyName("players")]
    public List<WebPlayerState>? Players { get; set; }
}

public sealed class WebPlayerState
{
    [JsonPropertyName("playerId")]
    public string? PlayerId { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("steamId")]
    public string? SteamId { get; set; }

    [JsonPropertyName("gameRole")]
    public string? GameRole { get; set; }

    [JsonPropertyName("isReady")]
    public bool IsReady { get; set; }

    [JsonPropertyName("undercoverTaskAckStage")]
    public string? UndercoverTaskAckStage { get; set; }
}

public enum PluginOutboundKind
{
    Event,
    EventBatch,
    Snapshot
}

public sealed class PluginOutboundMessage
{
    public PluginOutboundKind Kind { get; init; }
    public string? EventType { get; init; }
    public object Body { get; init; } = new();
    public string? MatchId { get; init; }
    public long Sequence { get; init; }
    public string TimestampUtc { get; init; } = string.Empty;

    public static PluginOutboundMessage ForEvent(string eventType, object body, string? matchId, long sequence, DateTimeOffset timestamp) => new()
    {
        Kind = PluginOutboundKind.Event,
        EventType = eventType,
        Body = body,
        MatchId = matchId,
        Sequence = sequence,
        TimestampUtc = timestamp.ToString("O")
    };

    public static PluginOutboundMessage ForSnapshot(object body, long sequence, DateTimeOffset timestamp) => new()
    {
        Kind = PluginOutboundKind.Snapshot,
        Body = body,
        Sequence = sequence,
        TimestampUtc = timestamp.ToString("O")
    };

    public static PluginOutboundMessage ForEventBatch(IReadOnlyList<PluginTelemetryEvent> events, string? matchId, long sequence, DateTimeOffset timestamp) => new()
    {
        Kind = PluginOutboundKind.EventBatch,
        Body = events,
        MatchId = matchId,
        Sequence = sequence,
        TimestampUtc = timestamp.ToString("O")
    };
}


public sealed class PluginGameLoginCodeResponse
{
    [JsonPropertyName("purpose")]
    public string? Purpose { get; set; }

    [JsonPropertyName("success")]
    public bool Success { get; set; }

    [JsonPropertyName("code")]
    public string? Code { get; set; }

    [JsonPropertyName("expiresInSeconds")]
    public int ExpiresInSeconds { get; set; }

    [JsonPropertyName("steamId")]
    public string? SteamId { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }
}

public sealed class PluginCommand
{
    // Retained on the transaction for ACK retries; never trust a result from the request.
    [JsonIgnore] public GameModeResult? ModeResult { get; set; }

    [JsonPropertyName("id")]
    public string? Id { get; set; }

    [JsonPropertyName("type")]
    public string? Type { get; set; }

    [JsonPropertyName("payload")]
    public JsonElement Payload { get; set; }
}

public sealed class PluginHeartbeatResponse
{
    [JsonPropertyName("bindingStatus")] public Dictionary<string, bool>? BindingStatus { get; set; }
    [JsonPropertyName("playerProfiles")] public PlayerProfileHeartbeat? PlayerProfiles { get; set; }
    [JsonPropertyName("matchController")] public string? MatchController { get; set; }
    [JsonPropertyName("matchRuntimeEnabled")] public bool MatchRuntimeEnabled { get; set; }
    [JsonPropertyName("matchRuntime")] public MatchRuntimeSnapshot? MatchRuntime { get; set; }
    [JsonPropertyName("matchCombatThrough")] public long MatchCombatThrough { get; set; }
    [JsonPropertyName("matchRuntimeDefinition")] public JsonElement MatchRuntimeDefinition { get; set; }
    [JsonPropertyName("matchRestorePoints")] public List<RoundRestorePoint> MatchRestorePoints { get; set; } = [];
    [JsonPropertyName("abilityModeEnabled")] public bool AbilityModeEnabled { get; set; }
    [JsonPropertyName("abilitySyncConfirmed")] public bool AbilitySyncConfirmed { get; set; }

    [JsonPropertyName("gameModeId")]
    public string? GameModeId { get; set; }

    [JsonPropertyName("gameModeRevision")]
    public long? GameModeRevision { get; set; }

    [JsonPropertyName("matchId")]
    public string? MatchId { get; set; }

    [JsonPropertyName("phase")]
    public string? Phase { get; set; }

    [JsonPropertyName("commands")]
    public List<PluginCommand>? Commands { get; set; }

    [JsonPropertyName("scoreCT")]
    public int ScoreCT { get; set; }

    [JsonPropertyName("scoreT")]
    public int ScoreT { get; set; }

    [JsonPropertyName("currentRound")]
    public int CurrentRound { get; set; }

    [JsonPropertyName("matchFinished")]
    public bool MatchFinished { get; set; }
}

internal sealed class PlayerEquipmentSnapshot
{
    [JsonPropertyName("activeWeapon")]
    public string ActiveWeapon { get; set; } = string.Empty;

    [JsonPropertyName("weapons")]
    public string[] Weapons { get; set; } = Array.Empty<string>();

    [JsonPropertyName("grenadeCount")]
    public int GrenadeCount { get; set; }

    [JsonPropertyName("activeWeaponIsKnife")]
    public bool ActiveWeaponIsKnife { get; set; }

    [JsonPropertyName("armor")]
    public int Armor { get; set; }

    [JsonPropertyName("hasHelmet")]
    public bool HasHelmet { get; set; }
}

internal sealed class PluginAccountRegisterResponse
    {
        public bool Success { get; set; }
        public string? LoginName { get; set; }
        public string? Error { get; set; }
    }

public sealed class AbilitySyncFinalAckEnvelope
{
    [JsonPropertyName("status")]
    public string Status { get; set; } = string.Empty;

    [JsonPropertyName("syncId")]
    public string SyncId { get; set; } = string.Empty;

    [JsonPropertyName("matchId")]
    public string MatchId { get; set; } = string.Empty;

    [JsonPropertyName("revision")]
    public int Revision { get; set; }

    [JsonPropertyName("contentDigest")]
    public string ContentDigest { get; set; } = string.Empty;

    [JsonPropertyName("appliedSeatCount")]
    public int AppliedSeatCount { get; set; }

    [JsonPropertyName("errorCode")]
    public string? ErrorCode { get; set; }

    [JsonPropertyName("errorMessage")]
    public string? ErrorMessage { get; set; }
}


public sealed class PluginHeartbeatRequest
{
    [JsonPropertyName("mapName")]
    public string MapName { get; set; } = string.Empty;

    [JsonPropertyName("matchController")]
    public string MatchController { get; set; } = "matchzy";

    [JsonPropertyName("matchRuntime")]
    public MatchRuntimeSnapshot? MatchRuntime { get; set; }

    [JsonPropertyName("matchRuntimeEvents")]
    public IReadOnlyList<MatchEvent> MatchRuntimeEvents { get; set; } = [];

    [JsonPropertyName("demoSegments")]
    public IReadOnlyList<string> DemoSegments { get; set; } = [];

    [JsonPropertyName("matchRestorePoints")]
    public IReadOnlyList<RoundRestorePoint> MatchRestorePoints { get; set; } = [];
}
