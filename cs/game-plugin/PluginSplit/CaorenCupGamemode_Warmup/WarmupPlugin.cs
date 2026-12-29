using CaorenCup.Contracts;
using CounterStrikeSharp.API.Core;

namespace CaorenCup.Gamemodes.Warmup;

public sealed class WarmupPlugin : BasePlugin, ICaorenCupWaitingModeProvider
{
    public override string ModuleName => "Caotai Cup 无限热身";
    public override string ModuleVersion => "2.10.0";
    public override string ModuleAuthor => "GrassBl0ck + AI";

    public GameModeDescriptor Descriptor => Mode;
    public static GameModeDescriptor Mode { get; } = new(
        "warmup", "无限热身", "CaorenCupGamemode_Warmup", [], null, 0,
        [
            new("mp_warmup_pausetimer", GameModeCvarType.Boolean, "1", WebEditable: false, GameEditable: false),
            new("mp_warmuptime", GameModeCvarType.Integer, "300", WebEditable: false, GameEditable: false),
            new("mp_warmuptime_all_players_connected", GameModeCvarType.Integer, "300", WebEditable: false, GameEditable: false),
            new("mp_endwarmup_player_count", GameModeCvarType.Integer, "0", WebEditable: false, GameEditable: false),
            new("bot_quota", GameModeCvarType.Integer, "0", WebEditable: false, GameEditable: false),
        ], ConfigFileName: "default_warmup.cfg") { WaitingOnly = true };

    public override void Load(bool hotReload)
    {
        // No countdown, players or match state: only compile the two mode callbacks.
        var setup = new WarmupPlan([], typeof(WarmupPlugin));
        setup.PrepareImmediately();
        CaorenCupGameModeRegistry.Register(this);
    }
    public override void Unload(bool hotReload) => CaorenCupGameModeRegistry.Unregister(this);

    public GameModeResult ValidateStart(GameModeStartRequest request, GameModeRuntimeContext context) =>
        GameModeResult.Ok("无限热身已就绪。");

    public GameModeResult OnWarmupStarted(GameModeRuntimeContext context) => OnLiveStarted(context);

    public GameModeResult OnLiveStarted(GameModeRuntimeContext context)
    {
        context.ExecuteServerCommand("bot_kick");
        context.ExecuteServerCommand("mp_warmup_start");
        return GameModeResult.Ok("无限热身已开始。");
    }

    public GameModeResult OnStopped(GameModeRuntimeContext context)
    {
        context.ExecuteServerCommand("mp_warmup_end");
        return GameModeResult.Ok("已结束无限热身。");
    }
}
