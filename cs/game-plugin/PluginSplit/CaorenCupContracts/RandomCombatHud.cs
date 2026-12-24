using CounterStrikeSharp.API.Core;

namespace CaorenCup.Contracts;

public enum RandomHudState { Normal, Ready, Charging, Cooldown, Active, Danger, Disabled, Exhausted }

public sealed record RandomHudReadout(string Label, RandomHudState State = RandomHudState.Normal,
    float Progress = 0, string Counter = "", string Feedback = "", float Until = 0);

public sealed record RandomCombatSnapshot(RandomPlayerView Player,
    IReadOnlyDictionary<string, RandomHudReadout> Values, int Health);

// Optional: older providers continue to supply their normal player view.
public interface IRandomCombatHud
{
    RandomCombatSnapshot? ReadCombatHud(CCSPlayerController player);
}
