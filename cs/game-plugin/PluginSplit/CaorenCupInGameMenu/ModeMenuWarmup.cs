using System.Reflection;
using System.Runtime.CompilerServices;
using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using Microsoft.Extensions.Logging;

namespace CaorenCup.Features.InGameMenu;

internal readonly record struct MenuWarmupSession(string ModeId, string? MatchId)
{
    internal static MenuWarmupSession? Resolve(ActiveGameModeState? state, string? waitingMode,
        ICaorenCupHostedMatchAdministration? hosted)
    {
        // A hosted match owns the server even when it is staging, live, or cancelling.
        if (hosted is not null)
            return hosted.ActiveWarmup is { } warmup ? new(warmup.ModeId, warmup.MatchId) : null;

        if (state is { Lifecycle: GameModeLifecycleState.Warmup, ModeId: { Length: > 0 } mode, MatchId: { Length: > 0 } match })
            return new(mode, match);

        // Waiting modes start immediately. Only prepare in the background once they are running.
        if (state is { Lifecycle: GameModeLifecycleState.Lobby or GameModeLifecycleState.Stopped }
            && waitingMode is { Length: > 0 })
            return new(waitingMode, null);

        return null;
    }
}

internal sealed class ModeMenuWarmup(Func<MenuWarmupSession, IReadOnlyList<Action>> commonSteps,
    Func<Action, Task>? schedule = null, Action<Exception>? reportFailure = null)
{
    private const double StepSpacingSeconds = .2;
    private readonly Func<Action, Task> _schedule = schedule ?? (step => Task.Run(step));
    private Preparation? _current;
    private Task? _inFlight;
    private double _nextStepAt;

    internal void Tick(MenuWarmupSession? session, double now, Func<RandomPlayerView?>? createRandomPreview = null)
    {
        if (_inFlight is { IsCompleted: true } completed)
        {
            _inFlight = null;
            if (completed.Exception?.InnerException is { } failure) reportFailure?.Invoke(failure);
        }
        if (session is not { } active)
        {
            Cancel();
            return;
        }

        if (_current is null || _current.Session != active || _current.CreateRandomPreview != createRandomPreview)
        {
            Cancel();
            var common = commonSteps(active);
            var steps = active.ModeId == "random" && createRandomPreview is not null
                ? RandomMenuWarmup.PreviewSteps(createRandomPreview).Concat(common).ToArray()
                : common;
            _current = new Preparation(active, createRandomPreview, steps);
            _nextStepAt = now + StepSpacingSeconds;
        }

        // A pure step already running may finish after cancellation. Never block the game
        // thread waiting for it or run two preparations side by side.
        if (_inFlight is not null || now < _nextStepAt || _current.TakeNextStep() is not { } step) return;
        _nextStepAt = now + StepSpacingSeconds;
        _inFlight = _schedule(step);
    }

    internal void Cancel()
    {
        _current?.Cancel();
        _current = null;
    }

    private sealed class Preparation(MenuWarmupSession session, Func<RandomPlayerView?>? createRandomPreview,
        IReadOnlyList<Action> steps)
    {
        private volatile bool _cancelled;
        private int _nextStep;
        internal MenuWarmupSession Session { get; } = session;
        internal Func<RandomPlayerView?>? CreateRandomPreview { get; } = createRandomPreview;

        internal void Cancel() => _cancelled = true;

        internal Action? TakeNextStep()
        {
            if (_nextStep >= steps.Count) return null;
            var step = steps[_nextStep++];
            return () =>
            {
                if (!_cancelled) step();
            };
        }
    }
}

public sealed partial class CaorenCupInGameMenuPlugin
{
    private ModeMenuWarmup _menuWarmup = null!;
    private bool _menuWarmupMapEnded;

    private void RegisterMenuWarmup()
    {
        _menuWarmup = new(CreateCommonWarmupSteps, reportFailure: error => Logger.LogWarning(error, "部分菜单预热未完成，将按正常流程加载菜单。"));
        RegisterListener<Listeners.OnMapEnd>(() =>
        {
            _menuWarmupMapEnded = true;
            _menuWarmup.Cancel();
        });
        RegisterListener<Listeners.OnMapStart>(_ => _menuWarmupMapEnded = false);
    }

    private void TickMenuWarmup()
    {
        MenuWarmupSession? session = null;
        if (_enabled && !_menuWarmupMapEnded)
        {
            var hosted = CaorenCupMatchAdministration.Hosted;
            var runtime = hosted is null ? CaorenCupCoreAccess.TryGet()?.GameModes : null;
            session = MenuWarmupSession.Resolve(runtime?.State, runtime?.RunningWaitingMode?.Id, hosted);
        }

        var random = session is { ModeId: "random" } ? CaorenCupRandomAccess.TryGet() : null;
        _menuWarmup.Tick(session, Server.EngineTime, random is null ? null : random.CreateWarmupPreview);
    }

    private IReadOnlyList<Action> CreateCommonWarmupSteps(MenuWarmupSession session) =>
        BuildCommonWarmupSteps(session, _playerCommands, _commandHelp);

    internal static IReadOnlyList<Action> BuildCommonWarmupSteps(MenuWarmupSession session,
        CommandHelpCatalog playerCommands, CommandHelpCatalog adminCommands)
    {
        List<Action> steps =
        [
            PrepareMenuCallbacks,
            PrepareHudSurface,
            () => PrepareCommandHelp(playerCommands, session.ModeId),
            () => PrepareCommandHelp(adminCommands, session.ModeId)
        ];
        if (session.MatchId is not null && FirstRoundGuideCopy.ContainsKey(session.ModeId))
            steps.Add(PrepareFirstRoundGuide);
        if (session.ModeId is "random" or "chaos")
            steps.Add(() => PrepareGuide(session.ModeId));
        if (session.ModeId == "random") steps.Add(PrepareRandomCallbacks);
        if (session.ModeId == "ability") steps.Add(PrepareAbilityCallbacks);
        return steps;
    }

    private static void PrepareGuide(string mode)
    {
        var guide = new FieldGuide(mode == "random" ? "cards" : "games");
        guide.Navigate("mods");
        var session = new PlayerStatsMatchSession();
        session.Observe(new(mode, GameModeLifecycleState.Live, 20, 1), "preview", DateTimeOffset.UnixEpoch);
        var tracker = session.Tracker;
        tracker.BeginRound([new("a", "A", 2), new("b", "B", 3)]);
        tracker.RecordShot("a", "ak47");
        tracker.RecordDamage("b", 50, "ak47", "a", 3, 2);
        tracker.Snapshot();
    }

    private static void PrepareCommandHelp(CommandHelpCatalog catalog, string mode)
    {
        var firstPage = catalog.ListPage(0);
        var command = "css_" + mode;
        var entry = catalog.Entries.FirstOrDefault(item => item.Console == command) ?? firstPage.FirstOrDefault();
        if (entry is not null) _ = catalog.DetailFragmentPages(entry);
    }

    private static void PrepareMenuCallbacks() => PrepareMethods(typeof(CaorenCupInGameMenuPlugin),
        nameof(OnPersonalMenuCommand), nameof(OpenPersonalMenu), nameof(SetPersonalView),
        nameof(RenderPersonalView), nameof(RenderPersonalHome), nameof(OnMenuCommand), nameof(OpenMenu),
        nameof(RenderPlayer), nameof(OnHudClicked), nameof(HandlePersonalClick),
        nameof(RenderCommandHelp), nameof(RenderHelpRows),
        nameof(OnPlayerStatsWeaponFire), nameof(OnPlayerStatsPlayerHurt), nameof(OnRandomMenuPlayerDeath));

    private static void PrepareHudSurface() => PrepareMethods(typeof(CustomHudMenuSurface),
        nameof(CustomHudMenuSurface.EnsureEntity), nameof(CustomHudMenuSurface.SetVariable),
        nameof(CustomHudMenuSurface.SetClass), nameof(CustomHudMenuSurface.SetInputCapture));

    private static void PrepareFirstRoundGuide() =>
        PrepareMethods(typeof(CaorenCupInGameMenuPlugin), nameof(RefreshFirstGuides), nameof(HandleFirstGuideClick));

    private static void PrepareRandomCallbacks() => PrepareMethods(typeof(CaorenCupInGameMenuPlugin),
        nameof(OnRandomMenuCommand), nameof(OpenRandomMenu), nameof(HandleRandomClick), nameof(RenderRandomMenu),
        nameof(OpenRoundRandomMenus), nameof(RefreshOpenPlayerStatsMenus));

    private static void PrepareAbilityCallbacks()
    {
        PrepareMethods(typeof(CaorenCupInGameMenuPlugin), nameof(RefreshAbilityMenus), nameof(RefreshCombatHud));
        RuntimeHelpers.PrepareMethod(((Func<CombatAbilityView, CombatHudContent>)CombatHudContent.FromAbility).Method.MethodHandle);
    }

    // Compile the actual entry points without invoking them: HUD entities and players
    // must only be accessed on the game thread when a real menu or guide is shown.
    private static void PrepareMethods(Type type, params string[] names)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        foreach (var name in names)
        {
            var method = type.GetMethod(name, flags) ?? throw new MissingMethodException(type.FullName, name);
            RuntimeHelpers.PrepareMethod(method.MethodHandle);
        }
    }
}
