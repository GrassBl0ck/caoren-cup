using CounterStrikeSharp.API.Core;

namespace CaorenCup.Contracts;

public sealed record GameAbilityRole(string Id, string Name, string Passive, string Active, bool Available, bool GlobalUnique);
public sealed record GameAbilityTeammate(string Name, string[] Choices, bool Confirmed);
public sealed record GameAbilitySeat(string SteamId, string Mode, bool CanAct, bool Confirmed,
    long Deadline, int Limit, int Batch, int BatchCount, string[] Selected, string[] Blocked, GameAbilityTeammate[] Teammates);
public sealed record GameAbilityMenuSnapshot(string MatchId, string Turn, string Phase, string[] Banned,
    GameAbilityRole[] Catalog, GameAbilitySeat[] Seats);
public sealed record GameAbilityMenuView(string MatchId, string Turn, string Phase, string[] Banned,
    GameAbilityRole[] Catalog, GameAbilitySeat? Seat);
public sealed record GameAbilityMenuAction(string Action, string? AbilityId = null, bool? Selected = null,
    string[]? ExpectedSelection = null);

public interface IGameAbilityMenuBridge
{
    GameAbilityMenuView? Read(CCSPlayerController player);
    bool Submit(CCSPlayerController player, GameAbilityMenuView view, GameAbilityMenuAction action);
}

public static class CaorenCupGameAbilityMenuAccess
{
    private static IGameAbilityMenuBridge? _bridge;

    public static IGameAbilityMenuBridge? Current => Volatile.Read(ref _bridge);
    public static void Publish(IGameAbilityMenuBridge bridge) => Volatile.Write(ref _bridge, bridge);
    public static void Withdraw(IGameAbilityMenuBridge bridge) =>
        Interlocked.CompareExchange(ref _bridge, null, bridge);
}

public sealed record PersonalAbilityMenuView(CombatAbilityView Status, string? MatchId, string? RoundKey, int NextChargePrice);

public interface IAbilityPersonalMenu
{
    PersonalAbilityMenuView? ReadPersonalAbility(CCSPlayerController player);
    void PurchaseCharge(CCSPlayerController player, string matchId, string roundKey, int expectedPrice);
}
