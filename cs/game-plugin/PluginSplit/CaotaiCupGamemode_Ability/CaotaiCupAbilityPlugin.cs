using Caoren;
using Caoren.AbilityMode;
using CaotaiCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Utils;
using System.Text.Json;

namespace CaotaiCup.Gamemodes.Ability;

public sealed partial class CaotaiCupAbilityPlugin : BasePlugin, ICaotaiCupAbilityApi, ICombatAbilityHud, IAbilityPersonalMenu,
    IConfirmedAbilityRosterSource, IAbilityRoleCatalogSource, IAbilityHistorySource
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private AbilityRoleSettings _roleSettings = new();
    private AbilitySeatAssignmentStore _assignments = null!;
    private CounterStrikeAbilityRuntimeAdapter _adapter = null!;
    private AbilityGameModeProvider _provider = null!;
    private AbilitySyncConfig? _activeConfig;

    public int ContractVersion => CaotaiCupAbilityAccess.CurrentContractVersion;
    public IReadOnlyList<GameAbilityRole> AbilityCatalog { get; private set; } = [];

    public override string ModuleName => "CaotaiCup Ability";
    public override string ModuleVersion => "2.10.1";
    public override string ModuleAuthor => "Graslock + AI";

    public override void Load(bool hotReload)
    {
        _roleSettings = LoadRoleSettings();
        var catalogRegistry = AbilityRoleRegistry.Create(_roleSettings);
        AbilityCatalog = Array.AsReadOnly(AbilityCatalogContract.Roles.Select(role => new GameAbilityRole(
            role.Id, role.Name, role.PassiveDescription, role.ActiveDescription, catalogRegistry.IsEnabled(role.Id),
            role.GlobalUnique)).ToArray());

        _assignments = new AbilitySeatAssignmentStore(Path.Combine(ModuleDirectory, "ability-assignments.json"));
        _assignments.Load();

        _adapter = new CounterStrikeAbilityRuntimeAdapter(
            this,
            _roleSettings,
            Path.Combine(ModuleDirectory, "ability-runtime-state.json"));
        // 中途分配不下发即时生效，而是在下一个回合开始时按分配表重建席位。
        _adapter.SeatConfigProvider = BuildPendingLocalConfig;
        _adapter.Register();
        AddCommand("css_ability_sync_begin", "内部异能配置开始", OnAbilitySyncBeginCommand);
        AddCommand("css_ability_sync_bans", "内部异能配置禁用名单", OnAbilitySyncBansCommand);
        AddCommand("css_ability_sync_seat", "内部异能配置席位", OnAbilitySyncSeatCommand);
        AddCommand("css_ability_sync_commit", "内部异能配置提交", OnAbilitySyncCommitCommand);
        AddCommand("css_ability_sync_reset", "内部异能配置重置", OnAbilitySyncResetCommand);
        AddCommand("css_ability_sync_clear", "内部异能配置清理", OnAbilitySyncClearCommand);
        LoadAbilitySyncState();
        // 跨重启恢复的运行时可能与最新分配表不一致，标记一次，让下一个回合自动对齐席位。
        if (_adapter.IsRuntimeRunning) _adapter.MarkSeatsDirty();

        _provider = new AbilityGameModeProvider(this);
        CaotaiCupGameModeRegistry.Register(_provider);
        CaotaiCupModuleRegistry.Register(new CaotaiCupModuleDescriptor(
            this,
            "ability",
            "异能模式 (Ability)",
            "AbilityMode",
            () => $" {ChatColors.Green}/ability{ChatColors.Default} : 查看异能指令；管理员先 /gm ability 再 /ability start；{ChatColors.Green}/ability_role <玩家> <职业>{ChatColors.Default} : 分配职业；{ChatColors.Green}/ult{ChatColors.Default} : 释放主动技能；{ChatColors.Green}/charge buy{ChatColors.Default} : 购买充能",
            () => _adapter.Controller.Runtime.State is { } state
                ? $"Ability: {state.Lifecycle} | 席位 {state.Seats.Count} | 回合 {state.CurrentRoundKey ?? "-"}"
                : "Ability: 尚未启动",
            () => "异能模式由统一 Gamemode Runtime 管理，职业与充能规则由异能模式插件执行。",
            () => null,
            null));

        foreach (var prefix in new[] { "css_", string.Empty })
        {
            AddCommand($"{prefix}ability_role", "为玩家分配异能职业：/ability_role <玩家> <职业>", (player, info) => RunAssignmentCommand(player, () => OnAssignCommand(player, info)));
            AddCommand($"{prefix}ability_roles", "查看异能职业分配", OnListCommand);
            AddCommand($"{prefix}ability_me", "查看自己当前的异能职业", OnMyRoleCommand);
            AddCommand($"{prefix}ability_role_clear", "清除单个玩家的异能职业：/ability_role_clear <玩家>", (player, info) => RunAssignmentCommand(player, () => OnClearOneCommand(player, info)));
            AddCommand($"{prefix}ability_roles_clear", "清空异能职业分配", (player, info) => RunAssignmentCommand(player, () => OnClearCommand(player, info)));
        }

        CaotaiCupAbilityAccess.Publish(this);
        Server.ExecuteCommand("css_ability_runtime_ready");
    }

    public override void Unload(bool hotReload)
    {
        CaotaiCupAbilityAccess.Withdraw(this);
        _adapter?.Unload(hotReload);
        if (_provider is not null) CaotaiCupGameModeRegistry.Unregister(_provider);
        CaotaiCupModuleRegistry.Unregister(this);
    }

    public CombatAbilityView? GetHud(CCSPlayerController player) => _adapter.ReadHud(player);

    public PersonalAbilityMenuView? ReadPersonalAbility(CCSPlayerController player)
    {
        var state = _adapter.Controller.Runtime.State;
        var ability = _adapter.ReadHud(player, includeHidden: true);
        var seat = _adapter.FindSeat(player);
        return ability is null || state is null || seat is null
            ? null : BuildPersonalAbilityView(ability, state, seat, _adapter.ReadChargePurchaseContext(player),
                player.InGameMoneyServices?.Account ?? 0);
    }

    internal static PersonalAbilityMenuView BuildPersonalAbilityView(
        CombatAbilityView ability, AbilityMatchState state, AbilitySeatState seat, ChargePurchaseContext context, int balance)
    {
        var blocked = AbilityCommandService.ChargePurchaseBlock(seat, context, balance);
        var price = seat.NextChargePrice;
        var hint = blocked?.Message ?? $"购买 1 点充能需要 ${price}，每回合限买 1 次。";
        // 只在报价有效时给出确认所需的回合键；状态变化会自动收起旧确认框。
        return new(ability with { Prompt = hint }, state.MatchId, blocked is null ? state.CurrentRoundKey : null, price);
    }

    public void PurchaseCharge(CCSPlayerController player, string matchId, string roundKey, int expectedPrice)
    {
        var state = _adapter.Controller.Runtime.State;
        if (state is null || state.MatchId != matchId || state.CurrentRoundKey != roundKey
            || _adapter.FindSeat(player)?.NextChargePrice != expectedPrice)
        {
            CaotaiCupChat.PrintToChat(player, "回合或价格已变化，请重新确认购买。");
            return;
        }
        _adapter.BuyCharge(player);
    }

    public bool IsRuntimeRunning => _adapter.Controller.Runtime.State is not null;

    public bool IsRunning => IsRuntimeRunning;

    public IReadOnlyDictionary<string, AbilityRoundUsage>? ReadRoundUsage(string? formalMatchId, string? roundKey)
    {
        var state = _adapter.Controller.Runtime.State;
        if (state?.Lifecycle != AbilityRuntimeLifecycle.Running || state.CurrentRoundKey is null) return null;
        if (_adapter.LocalRoundAuthority ? formalMatchId != null
            : state.MatchId != formalMatchId || state.CurrentRoundKey != roundKey) return null;
        return state.Seats.Values.ToDictionary(s => s.CurrentSteamId,
            s => new AbilityRoundUsage(s.AbilityId, s.Definition.Name, s.AbilityUsedThisRound, s.ChargePurchasedThisRound),
            StringComparer.Ordinal);
    }

    public CaotaiCupConfirmedAbilityRoster? ConfirmedRoster =>
        !_adapter.LocalRoundAuthority && _activeConfig is { AbilityModeEnabled: true } config && _adapter.Controller.Runtime.State is { } state
        && state.MatchId == config.MatchId && state.Revision == config.Revision && state.ContentDigest == config.ContentDigest
            ? new(config.MatchId, config.Revision, config.ContentDigest) : null;

    public string StatusText => _adapter.Controller.Runtime.State is { } state
        ? $"运行中 | 席位 {state.Seats.Count} | 回合 {state.CurrentRoundKey ?? "-"}"
        : $"未启动 | 已分配 {_assignments.Snapshot.Count} 人";

    public IReadOnlyList<CaotaiCupAbilityRoleInfo> Roles
    {
        get
        {
            var catalog = AbilityDefinitionCatalog.CreateProduction();
            var registry = AbilityRoleRegistry.Create(_roleSettings);
            return catalog.All
                .OrderBy(definition => definition.Id, StringComparer.Ordinal)
                .Select(definition => new CaotaiCupAbilityRoleInfo(
                    definition.Id,
                    definition.Name,
                    registry.IsEnabled(definition.Id)))
                .ToArray();
        }
    }

    private string? CurrentRole(CCSPlayerController player)
    {
        // While a match is armed or running, the live seat is authoritative.
        // A manual assignment may still be pending for a future round.
        if (IsRuntimeRunning) return _adapter.FindSeat(player)?.AbilityId;
        return _assignments.TryGet(AbilityIdentity.KeyFor(player), out var role) ? role : null;
    }

    public IReadOnlyList<CaotaiCupAbilitySeatInfo> OnlinePlayers
    {
        get
        {
            var result = new List<CaotaiCupAbilitySeatInfo>();
            foreach (var player in Utilities.GetPlayers())
            {
                if (player is null || !player.IsValid || player.IsHLTV) continue;
                if (player.TeamNum != (int)CsTeam.Terrorist && player.TeamNum != (int)CsTeam.CounterTerrorist) continue;
                var key = AbilityIdentity.KeyFor(player);
                var abilityId = CurrentRole(player);
                result.Add(new CaotaiCupAbilitySeatInfo(key, player.PlayerName, abilityId ?? string.Empty, player.IsBot, player.UserId ?? 0));
            }

            return result;
        }
    }

    public IReadOnlyList<CaotaiCupAbilitySeatInfo> AssignedPlayers
    {
        get
        {
            var result = new List<CaotaiCupAbilitySeatInfo>();
            foreach (var player in Utilities.GetPlayers())
            {
                if (player is null || !player.IsValid || player.IsHLTV) continue;
                var key = AbilityIdentity.KeyFor(player);
                if (CurrentRole(player) is { } abilityId)
                    result.Add(new CaotaiCupAbilitySeatInfo(key, player.PlayerName, abilityId, player.IsBot, player.UserId ?? 0));
            }

            return result;
        }
    }

    public GameModeResult ValidateRoster()
    {
        var config = BuildConfig(keepMatchId: false);
        if (config.Seats.Count == 0)
            return GameModeResult.Fail("还没有为任何玩家分配异能职业，无法启动异能模式。");

        var validation = _adapter.ValidateRoleConfig(config);
        return validation.Ok
            ? GameModeResult.Ok($"异能阵容检查通过：{config.Seats.Count} 名玩家。")
            : GameModeResult.Fail(validation.Message);
    }

    public GameModeResult StartRuntime()
    {
        var config = BuildConfig(keepMatchId: true);
        if (config.Seats.Count == 0)
            return GameModeResult.Fail("还没有为任何玩家分配异能职业，无法启动异能模式。");

        var validation = _adapter.ValidateRoleConfig(config);
        if (!validation.Ok) return GameModeResult.Fail(validation.Message);

        var start = _adapter.StartLocally(config, ResolveRoundSequence());
        if (!start.Ok) return GameModeResult.Fail($"异能运行时启动失败：{start.Code}");

        _activeConfig = config;
        _adapter.SaveConfirmedConfig(config);
        Console.WriteLine($"[草台杯] 异能运行时已启动，席位 {config.Seats.Count}，比赛 {config.MatchId}。");
        return GameModeResult.Ok($"异能运行时已启动，共 {config.Seats.Count} 名玩家。");
    }

    internal void PrepareLocalWarmup(TimeSpan remaining) => _adapter.PrepareLocalWarmup(remaining);

    public GameModeResult StopRuntime()
    {
        if (_adapter.Controller.Runtime.State is not null) _adapter.ClearRuntime();
        _activeConfig = null;
        Console.WriteLine("[草台杯] 异能运行时已停止。");
        return GameModeResult.Ok("异能运行时已停止。");
    }

    public RuntimeOperationResult Assign(string steamId, string abilityId)
    {
        var catalog = AbilityDefinitionCatalog.CreateProduction();
        if (!catalog.TryGet(abilityId, out _)) return new RuntimeOperationResult(false, "UNKNOWN_ROLE");
        if (!_roleSettingsAllows(abilityId)) return new RuntimeOperationResult(false, "ROLE_DISABLED");
        _assignments.Set(steamId, abilityId);
        if (_adapter.IsRuntimeRunning) _adapter.MarkSeatsDirty();
        return new RuntimeOperationResult(true);
    }

    public bool RemoveAssignment(string steamId)
    {
        var removed = _assignments.Remove(steamId);
        if (removed && _adapter.IsRuntimeRunning) _adapter.MarkSeatsDirty();
        return removed;
    }

    public void ClearAssignments()
    {
        _assignments.Clear();
        if (_adapter.IsRuntimeRunning) _adapter.MarkSeatsDirty();
    }

    public IReadOnlyDictionary<string, string> Assignments => _assignments.Snapshot;

    private bool _roleSettingsAllows(string abilityId)
    {
        var registry = AbilityRoleRegistry.Create(_roleSettings);
        return registry.IsEnabled(abilityId);
    }

    private AbilitySyncConfig? BuildPendingLocalConfig()
    {
        // A web roster is locked by its BP digest, not the local admin assignment file.
        if (!_adapter.LocalRoundAuthority || _adapter.Controller.Runtime.State is not { } state) return null;
        var config = BuildConfig(keepMatchId: true);
        var current = state.Seats.Values.ToDictionary(seat => seat.CurrentSteamId, StringComparer.Ordinal);
        config.Seats.RemoveAll(seat => current.ContainsKey(seat.SteamId));
        foreach (var seat in current.Values)
        {
            // A disconnected player keeps their seat. A side swap is not a roster change.
            if (!_assignments.TryGet(seat.CurrentSteamId, out var abilityId)) continue;
            config.Seats.Add(new AbilitySyncSeat
            {
                PlayerId = seat.SeatId, SteamId = seat.CurrentSteamId, RosterTeam = seat.RosterTeam,
                InitialSide = seat.InitialSide, AbilityId = abilityId
            });
        }
        config.ContentDigest = AbilitySyncDigest.Compute(config);
        return config;
    }

    private AbilitySyncConfig BuildConfig(bool keepMatchId)
    {
        var seats = new List<AbilitySyncSeat>();
        foreach (var player in Utilities.GetPlayers())
        {
            if (player is null || !player.IsValid || player.IsHLTV) continue;
            var team = player.TeamNum;
            if (team != (int)CsTeam.Terrorist && team != (int)CsTeam.CounterTerrorist) continue;
            var seatKey = AbilityIdentity.KeyFor(player);
            if (!_assignments.TryGet(seatKey, out var abilityId)) continue;

            var rosterTeam = team == (int)CsTeam.CounterTerrorist ? "A" : "B";
            seats.Add(new AbilitySyncSeat
            {
                PlayerId = seatKey,
                SteamId = seatKey,
                RosterTeam = rosterTeam,
                InitialSide = rosterTeam == "A" ? "CT" : "T",
                AbilityId = abilityId,
            });
        }

        var matchId = keepMatchId && _activeConfig is not null
            ? _activeConfig.MatchId
            : $"{Server.MapName}-{DateTime.UtcNow:yyyyMMddHHmmss}";

        var config = new AbilitySyncConfig
        {
            ProtocolVersion = 1,
            SyncId = Guid.NewGuid().ToString("N"),
            MatchId = matchId,
            Revision = keepMatchId && _activeConfig is not null ? _activeConfig.Revision : 1,
            CatalogVersion = AbilityCatalogVersion,
            AbilityModeEnabled = true,
            BannedAbilityIds = [],
            Seats = seats,
        };
        config.ContentDigest = AbilitySyncDigest.Compute(config);
        return config;
    }

    private static string AbilityCatalogVersion => AbilityCatalogContract.Version;

    private static int ResolveRoundSequence()
    {
        try
        {
            var rules = Utilities.FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules")
                .FirstOrDefault()?.GameRules;
            return Math.Max(1, (rules?.TotalRoundsPlayed ?? 0) + 1);
        }
        catch
        {
            return 1;
        }
    }

    private AbilityRoleSettings LoadRoleSettings()
    {
        var path = Path.Combine(ModuleDirectory, "ability-roles.json");
        if (!File.Exists(path)) return new AbilityRoleSettings();
        try
        {
            return JsonSerializer.Deserialize<AbilityRoleSettings>(File.ReadAllText(path), JsonOptions) ?? new AbilityRoleSettings();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[草台杯] 异能职业开关配置读取失败，使用默认值：{ex.Message}");
            return new AbilityRoleSettings();
        }
    }

    private static bool HasRoot(CCSPlayerController? player) =>
        player is null || AdminManager.PlayerHasPermissions(player, "@css/root");

    private static void RunAssignmentCommand(CCSPlayerController? player, Action command)
    {
        try { command(); }
        catch (IOException ex)
        {
            Console.WriteLine($"[草台杯] {ex.Message}：{ex.InnerException?.Message}");
            Reply(player, "职业分配保存失败，原分配未变。请检查插件目录写入权限和可用空间后重试。");
        }
    }

    private void OnAssignCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (!HasRoot(player))
        {
            CaotaiCupChat.PrintToChat(player!, "你没有权限分配异能职业。");
            return;
        }

        if (info.ArgCount < 3)
        {
            Reply(player, "用法：/ability_role <玩家> <职业>");
            return;
        }

        var target = ResolveTarget(info.GetArg(1));
        if (target is null)
        {
            Reply(player, "找不到目标玩家。");
            return;
        }

        var abilityId = info.GetArg(2).Trim().ToLowerInvariant();
        var result = Assign(AbilityIdentity.KeyFor(target), abilityId);
        if (!result.Ok)
        {
            Reply(player, result.Code switch
            {
                "UNKNOWN_ROLE" => $"未知职业：{abilityId}",
                "ROLE_DISABLED" => $"职业 {abilityId} 当前未放行，请先在 ability-roles.json 中开启。",
                _ => $"分配失败：{result.Code}",
            });
            return;
        }

        var catalog = AbilityDefinitionCatalog.CreateProduction();
        var roleName = catalog.TryGet(abilityId, out var definition) ? definition.Name : abilityId;
        CaotaiCupChat.PrintToChatAll($"{target.PlayerName} 的异能职业已设为 {roleName}。{SeatSyncHint()}");
        if (target.IsBot)
            Reply(player, $"注意：bot 按名字识别（{AbilityIdentity.KeyFor(target)}），同名 bot 会被视为同一身份。");
    }

    /// <summary>运行时进行中时的席位同步提示（分配不会当场生效）。</summary>
    private string SeatSyncHint() =>
        _adapter.LocalRoundAuthority && _adapter.IsRuntimeRunning
            ? "将在下一回合开始时生效。" : "将在下次手动启动异能模式时生效。";

    /// <summary>玩家自查当前异能职业；绿色消息，仅执行者本人可见。</summary>
    private void OnMyRoleCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (player is null || !player.IsValid)
        {
            Console.WriteLine("[草台杯] 该命令需要由游戏内玩家执行。");
            return;
        }

        var abilityId = CurrentRole(player);
        if (string.IsNullOrWhiteSpace(abilityId))
        {
            Reply(player, "你还没有异能职业，请联系管理员分配。");
            return;
        }

        var catalog = AbilityDefinitionCatalog.CreateProduction();
        var roleName = catalog.TryGet(abilityId, out var definition) ? definition.Name : abilityId;
        Reply(player, $"你当前的异能职业：{roleName}");
    }

    private void OnListCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (!HasRoot(player))
        {
            CaotaiCupChat.PrintToChat(player!, "你没有权限查看异能职业分配。");
            return;
        }

        var assigned = AssignedPlayers;
        if (assigned.Count == 0)
        {
            Reply(player, "当前没有任何异能职业分配。");
            return;
        }

        Reply(player, $"当前异能分配（{assigned.Count} 人）：");
        foreach (var seat in assigned)
            Reply(player, $"  {seat.PlayerName} ({seat.SteamId}) -> {seat.AbilityId}");
    }

    private void OnClearOneCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (!HasRoot(player))
        {
            CaotaiCupChat.PrintToChat(player!, "你没有权限清除异能职业分配。");
            return;
        }

        if (info.ArgCount < 2)
        {
            Reply(player, "用法：/ability_role_clear <玩家>");
            return;
        }

        var target = ResolveTarget(info.GetArg(1));
        if (target is null)
        {
            Reply(player, "找不到目标玩家。");
            return;
        }

        var removed = RemoveAssignment(AbilityIdentity.KeyFor(target));
        if (removed) CaotaiCupChat.PrintToChatAll($"已清除 {target.PlayerName} 的异能职业分配。{SeatSyncHint()}");
        else Reply(player, $"{target.PlayerName} 当前没有异能职业分配。");
    }

    private void OnClearCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (!HasRoot(player))
        {
            CaotaiCupChat.PrintToChat(player!, "你没有权限清空异能职业分配。");
            return;
        }

        var count = Assignments.Count;
        ClearAssignments();
        if (count > 0) CaotaiCupChat.PrintToChatAll($"已清空所有异能职业分配（共 {count} 条）。{SeatSyncHint()}");
        else Reply(player, "当前没有异能职业分配，无需清空。");
    }

    private static void Reply(CCSPlayerController? player, string message)
    {
        if (player is not null) CaotaiCupChat.PrintToChat(player, message);
        else CaotaiCup.Contracts.CaotaiCupChat.PrintToConsole(message);
    }

    /// <summary>解析分配目标；允许 bot，按名字或 #userId 匹配。同名 bot 取第一个。</summary>
    private static CCSPlayerController? ResolveTarget(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var players = Utilities.GetPlayers().Where(p => p is { IsValid: true, IsHLTV: false }).ToList();

        if (input.StartsWith('#'))
        {
            if (int.TryParse(input[1..], out var userId))
                return players.FirstOrDefault(p => p.UserId == userId);
        }

        if (ulong.TryParse(input, out var steamId))
        {
            var bySteamId = players.FirstOrDefault(p => p.SteamID == steamId);
            if (bySteamId is not null) return bySteamId;
        }

        return players.FirstOrDefault(p => p.PlayerName.Contains(input, StringComparison.OrdinalIgnoreCase));
    }
}

public sealed class AbilityGameModeProvider(CaotaiCupAbilityPlugin plugin) : ICaotaiCupGameModeProvider
{
    public GameModeDescriptor Descriptor { get; } = new(
        "ability",
        "Ability（异能）",
        "CaotaiCupGamemode_Ability",
        Array.Empty<string>(),
        null,
        GameModeDefaults.WarmupSeconds,
        new[]
        {
            new GameModeCvarDefinition("mp_freezetime", GameModeCvarType.Integer, "12", "0", "60"),
            new GameModeCvarDefinition("mp_roundtime_defuse", GameModeCvarType.Decimal, "1.92", "0.1", "15"),
            new GameModeCvarDefinition("mp_round_restart_delay", GameModeCvarType.Decimal, "7", "0", "30"),
            new GameModeCvarDefinition("mp_maxrounds", GameModeCvarType.Integer, "24", "1", "100"),
            new GameModeCvarDefinition("mp_halftime", GameModeCvarType.Boolean, "1"),
            new GameModeCvarDefinition("mp_warmuptime", GameModeCvarType.Integer, "20", "1", "300", WarmupOnly: true),
            new GameModeCvarDefinition("mp_warmup_pausetimer", GameModeCvarType.Boolean, "1", WebEditable: false, GameEditable: false, WarmupOnly: true),
            new GameModeCvarDefinition("mp_startmoney", GameModeCvarType.Integer, "800", "0", "65535"),
            new GameModeCvarDefinition("mp_buytime", GameModeCvarType.Decimal, "20", "0", "99999"),
            new GameModeCvarDefinition("mp_buy_anywhere", GameModeCvarType.Boolean, "0"),
        },
        ConfigFileName: "default_ability.cfg");

    public GameModeResult ValidateStart(GameModeStartRequest request, GameModeRuntimeContext context)
    {
        if (!Descriptor.SupportsMap(request.MapName))
            return GameModeResult.Fail($"Ability 不支持当前地图：{request.MapName}");
        return plugin.ValidateRoster();
    }

    public GameModeResult OnWarmupStarted(GameModeRuntimeContext context)
    {
        var entry = System.Diagnostics.Stopwatch.GetTimestamp();
        var started = plugin.StartRuntime();
        if (started.Success)
            plugin.PrepareLocalWarmup(TimeSpan.FromSeconds(context.WarmupSeconds) - System.Diagnostics.Stopwatch.GetElapsedTime(entry));
        context.Notify($"[草台杯] {started.Message}");
        return started;
    }

    public GameModeResult OnLiveStarted(GameModeRuntimeContext context)
    {
        context.ExecuteServerCommand("mp_warmup_end");
        return GameModeResult.Ok("Ability 正式比赛已开始。");
    }

    public GameModeResult OnStopped(GameModeRuntimeContext context)
    {
        plugin.StopRuntime();
        return GameModeResult.Ok("Ability 已停止。");
    }
}
