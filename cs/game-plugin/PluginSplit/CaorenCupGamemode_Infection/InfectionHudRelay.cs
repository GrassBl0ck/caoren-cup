namespace CaorenCup.Gamemodes.Infection;

// Only translate the authoritative runtime state. The HUD session owns text, panels and per-player deltas.
internal static class InfectionHudRelay
{
    internal static InfectionHudRound? Round(InfectionRoundState? state, double now, InfectionEventHud? effect)
    {
        if (state is not { } round || !round.IsOpenAt(now)) return null;
        var title = effect?.Kind switch
        {
            InfectionEventKind.C4 => $"天降 C4 · {effect.Value.Site} 点撤离",
            InfectionEventKind.Insight => "洞察全局",
            InfectionEventKind.Timescale => "时间加速",
            _ => null,
        };
        InfectionHudEvent? active = title is not null && effect is { SecondsLeft: > 0 } ev ? new(title, ev.SecondsLeft) : null;
        return new(round.Deadline - now, round.LivingGuards, round.Kills, round.KillGoal, active);
    }

    internal static InfectionHudPlayer Player(InfectionHudRecipient recipient, InfectionSide side,
        double? protection, InfectionTerritorySide? territory, int captureBlend = 0) => side switch
    {
        InfectionSide.Guard => new(recipient, InfectionHudRole.Guard, Territory: territory, CaptureBlend: captureBlend),
        InfectionSide.Infected => new(recipient, InfectionHudRole.Infected, protection, territory, captureBlend),
        _ => new(recipient, InfectionHudRole.Observer),
    };

    internal static int Blend(InfectionTerritorySide capturing, TimeSpan progress)
    {
        var step = (int)(10 * progress.TotalSeconds / InfectionTerritoryRound.CaptureDuration.TotalSeconds);
        if (step is < 1 or > 9) return 0;
        return capturing == InfectionTerritorySide.T ? step : 10 - step;
    }
}
