using CaorenCup.Contracts;

namespace CaorenDuel;

public sealed class DuelGameModeProvider(
    Func<GameModeResult> validateRoster,
    Func<GameModeRuntimeContext, GameModeResult> startWarmup,
    Func<GameModeRuntimeContext, GameModeResult> startLive,
    Func<GameModeResult> stop,
    Action<IReadOnlyList<string>, ActiveGameModeState, Action<string>> handleCommand) : ICaorenCupLocalGameModeProvider
{
    public GameModeDescriptor Descriptor { get; } = new(
        "duel", "Duel（单挑）", "CaorenCupGamemode_Duel", [], null, GameModeDefaults.WarmupSeconds,
        DuelRuntimePolicy.DescribeCvars(), ConfigFileName: "default_duel.cfg");

    public GameModeResult ValidateStart(GameModeStartRequest request, GameModeRuntimeContext context)
    {
        if (string.IsNullOrWhiteSpace(request.MapName) ||
            !string.Equals(request.MapName, context.GetCurrentMap(), StringComparison.OrdinalIgnoreCase))
            return GameModeResult.Fail("单挑只能在当前地图启动；请先使用 /duel maps 或 /duel map 换图。");
        if (request.Overrides.Count != 0)
            return GameModeResult.Fail("单挑参数请使用 /duel 中列出的命令设置。");
        return validateRoster();
    }

    public GameModeResult OnWarmupStarted(GameModeRuntimeContext context) => startWarmup(context);
    public GameModeResult VerifyWarmup(GameModeRuntimeContext context) => validateRoster();
    public GameModeResult OnLiveStarted(GameModeRuntimeContext context) => startLive(context);
    public GameModeResult OnStopped(GameModeRuntimeContext context) => stop();

    public void HandleCommand(IReadOnlyList<string> args, ActiveGameModeState state, Action<string> reply) =>
        handleCommand(args, state, reply);
}
