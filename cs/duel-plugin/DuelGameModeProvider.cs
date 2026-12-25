using CaorenCup.Contracts;

namespace CaorenDuel;

public sealed class DuelGameModeProvider(
    Func<GameModeResult> validateRoster,
    Func<GameModeRuntimeContext, GameModeResult> startWarmup,
    Func<GameModeRuntimeContext, GameModeResult> startLive,
    Func<GameModeResult> stop,
    Action<IReadOnlyList<string>, ActiveGameModeState, Action<string>> handleCommand) : ICaorenCupLocalGameModeProvider, IWarmupParticipant
{
    public WarmupPlan Preparation { get; } = new([RehearseRound],
        typeof(CaorenDuelPlugin), typeof(DuelRuntimePolicy), typeof(DuelGameSession));

    internal static void RehearseRound()
    {
        var session = new DuelGameSession();
        var seats = Enumerable.Range(0, 10).Select(i => new DuelParticipant($"warmup-{i}", $"seat-{i}",
            i < 5 ? DuelTeam.Terrorist : DuelTeam.CounterTerrorist)).ToArray();
        if (!session.TryStart(seats, out var error)) throw new InvalidOperationException(error);
        var inputs = seats.Select(p => new DuelPlayerLoadoutInput(p.SteamId, "weapon_ak47", "weapon_glock"));
        foreach (var stage in new[] { DuelStage.Pistol, DuelStage.Rifle, DuelStage.Sniper })
        {
            session.MarkRoundStarted();
            var plans = DuelRuntimePolicy.BuildSteamBoundLoadoutPlans(stage, inputs);
            foreach (var plan in plans.Values)
                new DuelPreferredWeaponSelection().TryIssue(null, plan.Rule);
            session.RecordRoundEnd(DuelTeam.Terrorist);
        }
        _ = DuelRuntimePolicy.CanApplyDuelLoadoutCallback(new(1, 1, 1, 1, false, true, true, true,
            10, 10, 20, 20, 2, 2, 30, 30));
    }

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
