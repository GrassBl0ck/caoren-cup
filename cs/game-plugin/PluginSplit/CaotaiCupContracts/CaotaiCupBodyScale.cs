using System.Globalization;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaotaiCup.Contracts;

/// <summary>Serial-bearing pawn ownership for temporary body scale effects. Call on the game thread.</summary>
public static class CaotaiCupBodyScale
{
    private readonly record struct Lease(object Owner, float? BeforeCycle = null);
    private static readonly Dictionary<uint, Lease> Owners = [];

    public static bool HasTemporaryScale(uint pawnId) => Owners.ContainsKey(pawnId);

    public static bool TryApplyManual(CCSPlayerPawn pawn, float scale) =>
        !Owners.ContainsKey(pawn.EntityHandle.Raw) && TryWrite(pawn, scale);

    public static bool TryApplyTemporary(CCSPlayerPawn pawn, object owner, float scale)
    {
        var id = pawn.EntityHandle.Raw;
        if (Owners.TryGetValue(id, out var previous))
            return ReferenceEquals(previous.Owner, owner) && TryWrite(pawn, scale);
        if (!TryWrite(pawn, scale)) return false;
        Owners[id] = new(owner);
        return true;
    }

    // A mode may have borrowed a pawn partway through /fv. Its own snapshot is then
    // a single animation frame, not the scale to restore once the mode releases it.
    public static void RestoreCycle(CCSPlayerPawn pawn, float original)
    {
        var id = pawn.EntityHandle.Raw;
        if (Owners.TryGetValue(id, out var lease))
            Owners[id] = lease with { BeforeCycle = original };
        else
            TryWrite(pawn, original);
    }

    public static void ReleaseTemporary(uint id, object owner, float original, float applied)
    {
        if (!Owners.TryGetValue(id, out var lease) || !ReferenceEquals(lease.Owner, owner)) return;
        Owners.Remove(id);
        if (new CHandle<CCSPlayerPawn>(id).Value is { IsValid: true } pawn &&
            pawn.CBodyComponent?.SceneNode is { } node &&
            Math.Abs(node.GetSkeletonInstance().Scale - applied) < .005f)
            TryWrite(pawn, lease.BeforeCycle ?? original);
    }

    private static bool TryWrite(CCSPlayerPawn pawn, float scale)
    {
        if (!float.IsFinite(scale) || scale <= 0 || !pawn.IsValid || pawn.CBodyComponent?.SceneNode is not { } node)
            return false;
        var id = pawn.EntityHandle.Raw;
        node.GetSkeletonInstance().Scale = scale;
        pawn.AcceptInput("SetScale", null, null, scale.ToString("R", CultureInfo.InvariantCulture));
        Server.NextWorldUpdate(() =>
        {
            if (pawn.IsValid && pawn.EntityHandle.Raw == id)
                Utilities.SetStateChanged(pawn, "CBaseEntity", "m_CBodyComponent");
        });
        return true;
    }
}
