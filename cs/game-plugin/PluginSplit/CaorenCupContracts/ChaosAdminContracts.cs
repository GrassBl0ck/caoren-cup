using CounterStrikeSharp.API.Core;

namespace CaorenCup.Contracts;

public sealed record ChaosAdminEntry(string Id, string Name, string Hint, string[]? Allow = null);
public sealed record ChaosAdminView(long Revision, int Round, string Current, string Next,
    string? ScheduledGame, string[] ScheduledItems, int MaxModifiers,
    ChaosAdminEntry[] Games, ChaosAdminEntry[] Modifiers);

public interface IChaosAdminSource
{
    bool IsRunning { get; }
    ChaosAdminView? GetChaosAdminView(CCSPlayerController admin);
    GameModeResult ManageChaos(CCSPlayerController admin, long revision, string operation, string[] arguments);
}
