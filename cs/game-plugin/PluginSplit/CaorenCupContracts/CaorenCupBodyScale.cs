using System.Globalization;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Contracts;

/// <summary>Serial-bearing pawn ownership for temporary body scale effects. Call on the game thread.</summary>
public static class CaorenCupBodyScale
{
    private static readonly Dictionary<uint, object> Owners = [];

    public static bool TryApplyManual(CCSPlayerPawn pawn, float scale) =>
        !Owners.ContainsKey(pawn.EntityHandle.Raw) && TryWrite(pawn, scale);

    public static bool TryApplyTemporary(CCSPlayerPawn pawn, object owner, float scale)
    {
        var id = pawn.EntityHandle.Raw;
        if (Owners.TryGetValue(id, out var previous) && !ReferenceEquals(previous, owner)) return false;
        if (!TryWrite(pawn, scale)) return false;
        Owners[id] = owner;
        return true;
    }

    public static void ReleaseTemporary(uint id, object owner, float original, float applied)
    {
        if (!Owners.TryGetValue(id, out var previous) || !ReferenceEquals(previous, owner)) return;
        Owners.Remove(id);
        if (new CHandle<CCSPlayerPawn>(id).Value is { IsValid: true } pawn &&
            pawn.CBodyComponent?.SceneNode is { } node &&
            Math.Abs(node.GetSkeletonInstance().Scale - applied) < .005f)
            TryWrite(pawn, original);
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
