using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Contracts;

public static class CaorenCupPlayerMovement
{
    public static void SetMultiplier(CCSPlayerPawn pawn, float multiplier)
    {
        if (!pawn.IsValid) return;
        pawn.VelocityModifier = Math.Max(0.01f, multiplier);
        Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_flVelocityModifier");
    }

    public static bool Knockback(CCSPlayerPawn target, CCSPlayerPawn source, float horizontal, float lift,
        float retainedHorizontal = 0, float maxHorizontal = float.PositiveInfinity, bool retainUpward = false)
    {
        if (!target.IsValid || !source.IsValid || target.AbsOrigin is not { } end || source.AbsOrigin is not { } start)
            return false;
        var dx = end.X - start.X;
        var dy = end.Y - start.Y;
        var length = MathF.Sqrt(dx * dx + dy * dy);
        var scale = length >= 1 ? horizontal / length : 0;
        var velocity = target.AbsVelocity;
        target.Teleport(null, null, new Vector(
            Math.Clamp(velocity.X * retainedHorizontal + (length < 1 ? horizontal : dx * scale), -maxHorizontal, maxHorizontal),
            Math.Clamp(velocity.Y * retainedHorizontal + dy * scale, -maxHorizontal, maxHorizontal),
            retainUpward ? Math.Max(velocity.Z, lift) : lift));
        return true;
    }
}
