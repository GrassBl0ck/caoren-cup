using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Events;
using CaorenCup.Contracts;

namespace CaorenCup.Gamemodes.Rush;

/// <summary>官方 RUSH 模式的统一 Gamemode 启动入口。</summary>
public sealed class CaorenCupRushPlugin : BasePlugin
{
    private readonly RushGameModeProvider _provider = new();
    private bool _loaded;

    public override string ModuleName => "CaorenCup RUSH";
    public override string ModuleVersion => "2.9.2";
    public override string ModuleAuthor => "Graslock + AI";

    public override void Load(bool hotReload)
    {
        _loaded = true;
        RegisterEventHandler<EventBeginNewMatch>(OnBeginNewMatch, HookMode.Post);
        CaorenCupGameModeRegistry.Register(_provider);
        CaorenCupModuleRegistry.Register(new CaorenCupModuleDescriptor(
            this,
            "rush",
            "RUSH Mode Launcher (RUSH 模式启动)",
            "RushFeature",
            () => "/rush：查看 RUSH 模式指令。",
            () => "RUSH: Gamemode 已加载 | /rush",
            () => "RUSH 由统一 Gamemode Runtime 管理，并按模式策略切换到 rush_001。",
            () => null,
            null));
    }

    public override void Unload(bool hotReload)
    {
        _loaded = false;
        CaorenCupGameModeRegistry.Unregister(_provider);
        CaorenCupModuleRegistry.Unregister(this);
    }

    private HookResult OnBeginNewMatch(EventBeginNewMatch @event, GameEventInfo info)
    {
        if (!_loaded || !RushModePlan.IsRushMap(Server.MapName) ||
            CaorenCupCoreAccess.TryGet()?.GameModes.State is not
                { ModeId: "rush", Lifecycle: GameModeLifecycleState.Live } state) return HookResult.Continue;

        // Castle wins can reset the native limit. Restore this match's limit, not a hardcoded 15.
        var limit = _provider.RoundLimit(state);
        Server.ExecuteCommand(RushModePlan.RoundLimitCommand(limit));
        return HookResult.Continue;
    }

}

public sealed class RushGameModeProvider : ICaorenCupGameModeProvider, IWarmupParticipant
{
    public WarmupPlan Preparation { get; } = new([RehearseRoundLimit],
        typeof(CaorenCupRushPlugin), typeof(RushGameModeProvider));

    internal static void RehearseRoundLimit()
    {
        var draft = new RushGameModeProvider();
        var state = new ActiveGameModeState("rush", GameModeLifecycleState.Live, 20, 1)
        {
            CvarOverrides = new Dictionary<string, string> { ["mp_maxrounds"] = "15" }
        };
        _ = RushModePlan.RoundLimitCommand(draft.RoundLimit(state));
    }

    public GameModeDescriptor Descriptor { get; } = new(
        "rush",
        "RUSH",
        "CaorenCupGamemode_RUSH",
        new[] { RushModePlan.MapName },
        RushModePlan.MapName,
        GameModeDefaults.WarmupSeconds,
        new[]
        {
            new GameModeCvarDefinition("mp_freezetime", GameModeCvarType.Integer, "12", "0", "60"),
            new GameModeCvarDefinition("mp_roundtime_defuse", GameModeCvarType.Decimal, "1.5", "0.1", "15"),
            new GameModeCvarDefinition("mp_maxrounds", GameModeCvarType.Integer, "15", "1", "100"),
            new GameModeCvarDefinition("mp_halftime", GameModeCvarType.Boolean, "1"),
            new GameModeCvarDefinition("mp_warmuptime", GameModeCvarType.Integer, "20", "1", "300", WarmupOnly: true),
            new GameModeCvarDefinition("mp_warmup_pausetimer", GameModeCvarType.Boolean, "1", WebEditable: false, GameEditable: false, WarmupOnly: true),
            new GameModeCvarDefinition("mp_autoteambalance", GameModeCvarType.Boolean, "0"),
            new GameModeCvarDefinition("mp_limitteams", GameModeCvarType.Integer, "10", "0", "10"),
        },
        ConfigFileName: "default_rush.cfg");

    public GameModeResult ValidateStart(GameModeStartRequest request, GameModeRuntimeContext context)
    {
        if (string.IsNullOrWhiteSpace(request.MapName))
            return GameModeResult.Fail("RUSH 需要明确地图。");
        return GameModeResult.Ok("RUSH 地图和配置检查通过。");
    }

    private int _presetRoundLimit = 15;

    public int RoundLimit(ActiveGameModeState state) =>
        int.TryParse(state.CvarOverrides?.GetValueOrDefault("mp_maxrounds"), out var rounds) && rounds is >= 1 and <= 100
            ? rounds : _presetRoundLimit;

    public GameModeResult OnWarmupStarted(GameModeRuntimeContext context)
    {
        _presetRoundLimit = int.TryParse(context.ModePreset?.GetValueOrDefault("mp_maxrounds"), out var rounds)
            && rounds is >= 1 and <= 100 ? rounds : 15;
        context.ExecuteServerCommand("css_reset_plu");
        // Older Core versions do not apply the engine-mode keys from the preset.
        if (context.ModePreset?.ContainsKey("game_type") != true) context.ExecuteServerCommand("game_type 0");
        if (context.ModePreset?.ContainsKey("game_mode") != true) context.ExecuteServerCommand("game_mode 6");
        if (!RushModePlan.IsRushMap(context.GetCurrentMap()))
            context.ExecuteServerCommand($"changelevel {RushModePlan.MapName}");
        return GameModeResult.Ok("RUSH Warmup 已启动。");
    }

    public GameModeResult OnLiveStarted(GameModeRuntimeContext context)
    {
        context.ExecuteServerCommand("mp_warmup_end");
        return GameModeResult.Ok("RUSH 正式比赛已开始。");
    }

    public GameModeResult OnStopped(GameModeRuntimeContext context) =>
        GameModeResult.Ok("RUSH 已停止。");
}

public static class RushModePlan
{
    public const string MapName = "rush_001";

    public static IReadOnlyList<string> StartCommands { get; } = new[]
    {
        "css_reset_plu",
        "game_type 0",
        "game_mode 6",
        "changelevel rush_001",
    };

    public static IReadOnlyList<string> NewMatchCommands { get; } = [RoundLimitCommand(15)];
    internal static string RoundLimitCommand(int rounds) => $"mp_maxrounds {rounds}";

    public static bool IsRushMap(string? mapName) =>
        string.Equals(mapName?.Trim(), MapName, StringComparison.OrdinalIgnoreCase);
}
