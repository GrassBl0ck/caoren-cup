using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;

namespace CaorenCup.Contracts;

/// <summary>Tracks the current administrative freeze for each slot on the game thread.</summary>
public static class AdminPlayerFreeze
{
    private static readonly Dictionary<int, object> Tokens = [];

    public static Action? Acquire(CCSPlayerController player, bool keepExisting = false)
    {
        if (!player.IsValid || player.PlayerPawn.Value is not { IsValid: true } pawn) return null;
        var slot = player.Slot;
        MiniGameMovementAccess.CloseForMovementChange(slot);
        if (keepExisting && pawn.MoveType != MoveType_t.MOVETYPE_WALK) return null;
        var pawnHandle = player.PlayerPawn.Raw;
        SetMoveType(pawn, MoveType_t.MOVETYPE_INVALID);
        var token = new object();
        Tokens[slot] = token;

        return () =>
        {
            if (!Tokens.TryGetValue(slot, out var current) || !ReferenceEquals(current, token)) return;
            Tokens.Remove(slot);
            if (player.IsValid && player.PlayerPawn.Raw == pawnHandle && pawn.IsValid &&
                pawn.MoveType == MoveType_t.MOVETYPE_INVALID)
                SetMoveType(pawn, MoveType_t.MOVETYPE_WALK);
        };
    }

    public static void Cancel(int slot) => Tokens.Remove(slot);

    private static void SetMoveType(CCSPlayerPawn pawn, MoveType_t type)
    {
        pawn.MoveType = type;
        pawn.ActualMoveType = type;
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_MoveType");
    }
}
