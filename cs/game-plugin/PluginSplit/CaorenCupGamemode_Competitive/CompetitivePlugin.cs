using CaorenCup.Contracts;
using MatchRuntime = CaorenCup.Contracts.MatchRuntime;
using CounterStrikeSharp.API.Core;

namespace CaorenCup.Gamemodes.Competitive;

public sealed class CaorenCupCompetitivePlugin : BasePlugin
{
    private readonly CompetitiveGameModeProvider _provider = new();

    public override string ModuleName => "Caotai Cup Competitive";
    public override string ModuleVersion => "2.10.0";
    public override string ModuleAuthor => "Graslock + AI";

    public override void Load(bool hotReload)
    {
        CaorenCupGameModeRegistry.Register(_provider);
        CaorenCupModuleRegistry.Register(new CaorenCupModuleDescriptor(
            this,
            "competitive",
            "默认竞技模式 (Competitive)",
            "CompetitiveMode",
            () => "/competitive：查看竞技模式指令。",
            () => "Competitive: Gamemode 已加载 | /competitive",
            () => "Competitive 由统一 Gamemode Runtime 管理：网页或管理员完成配置后进入短暂 Warmup，再自动结束热身开始正式比赛。",
            () => null,
            null));
    }

    public override void Unload(bool hotReload)
    {
        CaorenCupGameModeRegistry.Unregister(_provider);
        CaorenCupModuleRegistry.Unregister(this);
    }

}

public sealed class CompetitiveGameModeProvider : ICaorenCupGameModeProvider, IWarmupParticipant
{
    public WarmupPlan Preparation { get; } = new([PrepareCompetition],
        typeof(CompetitiveGameModeProvider), typeof(MatchRuntime.FormalMatchRuntime),
        typeof(MatchRuntime.CompetitiveMatchRuntime), typeof(MatchRuntime.ReadyCoordinator));

    internal static void PrepareCompetition()
    {
        // A private controller has its own roster, score, timeline and event list.
        var controller = new MatchRuntime.CompetitiveMatchRuntime();
        var seats = Enumerable.Range(0, 10).Select(i => new MatchRuntime.MatchSeat($"s{i}",
            i < 5 ? MatchRuntime.RosterSide.A : MatchRuntime.RosterSide.B, $"warmup-{i}", $"seat-{i}", i % 5 == 0));
        controller.Load(new("warmup", 1, "de_dust2", "A", "B", MatchRuntime.EngineSide.Terrorist, seats.ToArray()));
        controller.BeginWarmup();
        controller.BeginReadyCheck();
        controller.BeginGoingLive();
        controller.ConfirmLive();
        var round = controller.OpenRound();
        controller.CompleteRound(round.RoundKey!, MatchRuntime.RosterSide.A);
    }

    public GameModeDescriptor Descriptor { get; } = new(
        "competitive",
        "Competitive",
        "CaorenCupGamemode_Competitive",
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
        ConfigFileName: "default_competitive.cfg");

    public GameModeResult ValidateStart(GameModeStartRequest request, GameModeRuntimeContext context) =>
        Descriptor.SupportsMap(request.MapName)
            ? GameModeResult.Ok("Competitive 地图和配置检查通过。")
            : GameModeResult.Fail($"Competitive 不支持当前地图：{request.MapName}");

    public GameModeResult OnWarmupStarted(GameModeRuntimeContext context)
    {
        foreach (var command in CompetitiveModePlan.StartCommands)
            context.ExecuteServerCommand(command);
        return GameModeResult.Ok("Competitive Warmup 已启动。");
    }

    public GameModeResult OnLiveStarted(GameModeRuntimeContext context)
    {
        context.ExecuteServerCommand("mp_warmup_end");
        return GameModeResult.Ok("Competitive 正式比赛已开始。");
    }

    public GameModeResult OnStopped(GameModeRuntimeContext context) =>
        GameModeResult.Ok("Competitive 已停止。");
}

public static class CompetitiveModePlan
{
    public static IReadOnlyList<string> StartCommands { get; } =
    [
        "css_reset_plu"
    ];
}
