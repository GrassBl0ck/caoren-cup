using CaorenCup.Contracts;
using CounterStrikeSharp.API.Core;

namespace CaorenCup.Gamemodes.Unbalanced;

public sealed class UnbalancedPlugin : BasePlugin
{
    private readonly SkillPoints _points = new();
    private UnbalancedModeProvider _provider = null!;

    public override string ModuleName => "Caotai Cup Unbalanced";
    public override string ModuleVersion => "2.10.0";

    public override void Load(bool hotReload)
    {
        _points.Init(this);
        _provider = new UnbalancedModeProvider(_points.EnterMode, _points.BeginLive, _points.ExitMode);
        RegisterListener<Listeners.OnMapEnd>(_provider.StopIfRunning);
        CaorenCupGameModeRegistry.Register(_provider);
    }

    public override void Unload(bool hotReload)
    {
        try { _provider.StopIfRunning(); }
        finally
        {
            _points.ExitMode();
            CaorenCupGameModeRegistry.Unregister(_provider);
        }
    }
}

public sealed class UnbalancedModeProvider(Action enterMode, Action beginLive, Action exitMode) : ICaorenCupGameModeProvider, IWarmupParticipant
{
    public WarmupPlan Preparation { get; } = new([RehearsePurchase], typeof(SkillPoints));

    internal static void RehearsePurchase()
    {
        var points = new SkillPoints(new Random(291));
        int balance = 5000;
        for (int i = 0; i < 3; i++)
            points.TryPurchase(1, SkillPoints.PointPrice(3, 5), balance, value => balance = value);
    }

    private Func<GameModeResult>? _requestStop;
    public GameModeDescriptor Descriptor { get; } = new(
        "unbalanced", "非对称竞技", "CaorenCupGamemode_Unbalanced", [], null, GameModeDefaults.WarmupSeconds,
        [
            new("mp_freezetime", GameModeCvarType.Integer, "15", "15", "15", WebEditable: false, GameEditable: false),
            new("mp_autoteambalance", GameModeCvarType.Boolean, "0", WebEditable: false, GameEditable: false),
            new("mp_limitteams", GameModeCvarType.Integer, "10", WebEditable: false, GameEditable: false)
        ], ConfigFileName: "default_unbalanced.cfg");

    public GameModeResult ValidateStart(GameModeStartRequest request, GameModeRuntimeContext context) =>
        GameModeResult.Ok("非对称竞技已就绪。");

    public GameModeResult OnWarmupStarted(GameModeRuntimeContext context)
    {
        _requestStop = context.RequestStop;
        enterMode();
        return GameModeResult.Ok("非对称竞技热身已开始，技能点已开启。");
    }

    public GameModeResult OnLiveStarted(GameModeRuntimeContext context)
    {
        beginLive();
        context.ExecuteServerCommand("mp_warmup_end");
        return GameModeResult.Ok("非对称竞技已开始。");
    }

    public GameModeResult OnStopped(GameModeRuntimeContext context)
    {
        _requestStop = null;
        exitMode();
        return GameModeResult.Ok("非对称竞技已停止。");
    }

    internal void StopIfRunning() => _requestStop?.Invoke();
}
