using CounterStrikeSharp.API.Core;
using Microsoft.Extensions.Logging;
using CaorenCup.Contracts;

namespace CaorenCup.Gamemodes.Infection;

// Integrate with the baseline on the game thread. The window's identity is the actual runtime
// Session reference, not a tick number, deadline, slot index, or process-wide mode flag.
internal sealed class InfectionEventRuntime
{
    private readonly InfectionEventNative _native;
    private readonly InfectionEventDirector _director;
    private InfectionRoundId? _round;
    private bool _paused;
    private bool _simulating = true;

    internal InfectionEventRuntime(Func<uint, uint, InfectionSide> liveSide, InfectionC4Map map, ILogger logger)
    {
        _native = new(liveSide, map, logger);
        _director = new(_native, TimeProvider.System, Random.Shared.Next,
            error => logger.LogError(error, "{Tag} 生化回合事件未完成", CaorenCupChat.Tag));
    }

    internal void VerifyMapSites() => _native.C4.VerifyMapSites();

    // Run following the baseline Pulse, so its deadline/settlement wins over a draw or blast.
    internal void AfterPulse(InfectionRoundState? window, double engineNow)
    {
        if (window is not { } w || !w.IsOpenAt(engineNow))
        {
            CloseRound();
            return;
        }
        if (!ReferenceEquals(w.Identity, _round))
        {
            CloseRound();
            _director.Open(w.Identity);
            _round = w.Identity;
        }
        _paused = !_simulating || InfectionEventNative.IsPaused();
        _director.Pulse(w.Identity, engineNow, accepting: true, paused: _paused);
    }

    // OnTick may stop during a server pause. Also check before world update, but never start a
    // gameplay effect from here (the baseline hasn't committed the current tick yet).
    internal void BeforeWorldUpdate(InfectionRoundState? window, double engineNow, bool simulating)
    {
        _simulating = simulating;
        if (_round is not { } round)
        {
            _director.RetryCleanup();
            return;
        }
        if (window is not { } w || !ReferenceEquals(w.Identity, round) || !w.IsOpenAt(engineNow))
        {
            CloseRound();
            return;
        }
        _paused = !simulating || InfectionEventNative.IsPaused();
        if (_paused) _director.Pulse(round, engineNow, accepting: true, paused: true);
        else if (_native.C4.HasEntity && !InfectionNativeC4.ReleaseRulesAllow()) _director.RejectC4();
    }

    internal void CloseRound()
    {
        var round = _round;
        _round = null;
        _paused = false;
        if (round is not null) _director.Close(round);
    }

    // Call at the native round boundary/start and as part of the existing retryable stop. Until
    // this succeeds the baseline must not open another session or replace this coordinator.
    internal void RequireClean() => _director.RequireClean();

    internal InfectionEventHud? GetHud(InfectionRoundState? window, double engineNow) =>
        !_paused && window is { } w && w.IsOpenAt(engineNow) && ReferenceEquals(w.Identity, _round) ? _director.Hud : null;

    internal void CheckTransmit(InfectionRoundState? window, double engineNow, CCheckTransmitInfoList list) =>
        _native.FilterTransmit(list, GetHud(window, engineNow) is { Kind: InfectionEventKind.Insight });

    internal void ObserveDamage(int tick, CCSPlayerPawn victim, CTakeDamageInfo info) =>
        _native.C4.ObserveDamage(tick, victim, info);

    internal bool OwnsDeath(int tick, uint pawn, string weapon, bool hasPlayerAttacker) =>
        _native.C4.OwnsDeath(tick, pawn, weapon, hasPlayerAttacker);
}
