using CaorenCup.Contracts;
using CaorenCup.Contracts.MatchRuntime;
using CounterStrikeSharp.API.Core;

namespace CaorenCup.Core;

public sealed partial class GameModeRuntime
{
    private bool _changingMap;
    private bool _disposed;
    private long _warmupStartedAt;
    private int _nextParticipant;
    private readonly WarmupPlan _common = new WarmupPlan([PrepareGuideClock], typeof(GameModeRuntime),
        typeof(FirstRoundGuideClock), typeof(GameModePause), typeof(CTakeDamageInfo))
        .LimitTo(typeof(CTakeDamageInfo), nameof(CTakeDamageInfo.GetHitGroup));

    private static void PrepareGuideClock()
    {
        var clock = new FirstRoundGuideClock();
        ulong[] readers = [1, 2, 3, 4];
        clock.Begin(new FirstRoundGuideMatch("preview", "random"), 0, readers);
        clock.Acknowledge(1, 1, 1);
        clock.Update(2, readers);
        clock.EndNativeFreeze();
    }

    internal void PrepareNext(FormalMatchRuntime? formal)
    {
        if (_changingMap || _disposed) return;
        MatchWarmup window;
        if (_state.Lifecycle == GameModeLifecycleState.Warmup)
        {
            if (_preparingWarmup || !OwnsMatch || _activeProvider == null ||
                _state.MatchId is not { Length: > 0 } id ||
                _state.WarmupSeconds * 1000L - (Environment.TickCount64 - _warmupStartedAt) <= 1500 ||
                _activeProvider.Descriptor.RequiredMap is not null && _warmupMap != _getCurrentMap()) return;
            window = new(id, _activeProvider.Descriptor.Id);
        }
        else if (formal?.PreparationWindow is { } hosted) window = hosted;
        else return;

        var provider = CaorenCupGameModeRegistry.Find(window.ModeId == "undercover" ? "competitive" : window.ModeId);
        if (provider?.Descriptor.Available != true || provider is not IWarmupParticipant mode ||
            _state.Lifecycle == GameModeLifecycleState.Warmup && !ReferenceEquals(provider, _activeProvider)) return;

        // Alternate participants so a large mode cannot starve the bridge or effects.
        // Resolve owners anew each tick: no old match callbacks survive a switch or unload.
        for (int i = 0; i < 4; i++)
        {
            int slot = _nextParticipant;
            _nextParticipant = (slot + 1) % 4;
            var plan = slot switch
            {
                0 => mode.Preparation,
                1 => CaorenCupMatchAdministration.BridgePreparation,
                2 when window.ModeId is "random" or "chaos" =>
                    (CaorenCupVisualEffects.TryGet() as IWarmupParticipant)?.Preparation,
                3 => _common,
                _ => null
            };
            if (plan?.Advance(window.MatchId) == true) break;
        }
    }
}
