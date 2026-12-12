using System.Numerics;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Gamemodes.Infection;

internal sealed class InfectionCurtainPreview
{
    private readonly List<CHandle<CDynamicProp>> _faces = [];
    private uint? _owner;
    private double _expires;

    internal bool Show(CCSPlayerController player, double now, InfectionTerritorySide ownedSide)
    {
        if (_owner is uint owner && owner != player.EntityHandle.Raw && now < _expires) return false;
        if (player is not { PawnIsAlive: true, PlayerPawn.Value: { IsValid: true, AbsOrigin: { } origin } pawn })
            return false;

        var feet = InfectionLiveNavigation.To3(origin);
        var yaw = pawn.EyeAngles.Y * MathF.PI / 180;
        var direction = new Vector3(MathF.Cos(yaw), MathF.Sin(yaw), 0);
        if (InfectionObjectTrace.LocateClearGround(feet + direction * 110) is not { } ground ||
            !InfectionObjectTrace.ClearContact(InfectionLiveNavigation.ToNative(feet + Vector3.UnitZ * 36),
                InfectionLiveNavigation.ToNative(InfectionLiveNavigation.To3(ground) + Vector3.UnitZ * 36), pawn))
            return false;

        var center = InfectionLiveNavigation.To3(ground);
        var faces = InfectionCurtainGeometry.MakeFaces(center - direction, center + direction,
            ownedSide, InfectionTerritorySide.Neutral);
        if (faces.Length == 0) return false;

        Stop();
        _owner = player.EntityHandle.Raw;
        _expires = now + 20;
        try
        {
            foreach (var face in faces) InfectionCurtainEntities.CreateFace(face, _faces);
        }
        catch
        {
            Stop();
            throw;
        }
        return true;
    }

    internal void Filter(CCheckTransmitInfoList list, double now, bool available)
    {
        if (_faces.Count == 0) return;
        foreach (var (info, player) in list)
        {
            if (available && now < _expires && player is { IsValid: true } && player.EntityHandle.Raw == _owner)
                continue;
            var always = !info.TransmitAlways.Equals(default(CFixedBitVecBase));
            foreach (var face in _faces)
            {
                if (face.Value is not { IsValid: true }) continue;
                info.TransmitEntities.Remove(face.Index);
                if (always) info.TransmitAlways.Remove(face.Index);
            }
        }
    }

    internal void Expire(double now, bool available)
    {
        if (_faces.Count > 0 && (!available || now >= _expires)) Stop();
    }

    internal void StopFor(uint owner)
    {
        if (_owner == owner) Stop();
    }

    internal void Stop()
    {
        _owner = null;
        _expires = 0;
        InfectionCurtainEntities.RemoveFaces(_faces);
    }

    // Old handles may refer to other entities after a changelevel.
    internal void ForgetMap()
    {
        _owner = null;
        _expires = 0;
        _faces.Clear();
    }
}
