using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Memory;

namespace CS2MiniGames.Framework;

public static class PlayerMovementGuard
{
    public static Action? Freeze(CCSPlayerController? controller)
    {
        if (controller is null || !controller.IsValid)
            return null;

        var pawn = controller.PlayerPawn.Value;
        if (pawn is null || !pawn.IsValid || pawn.MoveType != MoveType_t.MOVETYPE_WALK)
            return null;
        var handle = controller.PlayerPawn.Raw;
        try { SetMoveType(pawn, MoveType_t.MOVETYPE_NONE, 0); }
        catch
        {
            SetMoveType(pawn, MoveType_t.MOVETYPE_WALK, 2);
            throw;
        }
        return () =>
        {
            if (controller.IsValid && controller.PlayerPawn.Raw == handle &&
                pawn.IsValid && pawn.MoveType == MoveType_t.MOVETYPE_NONE)
                SetMoveType(pawn, MoveType_t.MOVETYPE_WALK, 2);
        };
    }

    private static void SetMoveType(CCSPlayerPawn pawn, MoveType_t moveType, int actualMoveType)
    {
        pawn.MoveType = moveType;
        Schema.SetSchemaValue(
            pawn.Handle,
            "CBaseEntity",
            "m_nActualMoveType",
            actualMoveType);
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_MoveType");
    }
}
