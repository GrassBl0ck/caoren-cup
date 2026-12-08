using System.Drawing;
using System.Numerics;
using CounterStrikeSharp.API.Core;

namespace CaorenCup.Gamemodes.Infection;

internal sealed class InfectionSupplyNative(InfectionTerritoryAddons territory, Action<string, Exception> report)
    : IInfectionSupplyWorld
{
    private static readonly InfectionBoxContact Shape = new(12, 16);
    private readonly InfectionObjectBeams _entities = new(report);

    public Vector3? FindLanding(Func<Vector3, bool> vacant) => territory.FindBoxLanding(vacant);

    public bool Create(string id, Vector3 floor)
    {
        _entities.Set(id, InfectionWorldMarker.Box(floor, Shape.HalfWidth, Shape.Height, Color.FromArgb(225, 98, 196, 255)));
        return Exists(id);
    }

    public bool Exists(string id) => _entities.FirstLive(id) is not null;
    public void Remove(string id) => _entities.Clear(id);
    public void Clear() => _entities.ClearAll();

    public bool Touches(InfectionPlayer player, Vector3 floor)
    {
        if (InfectionNative.Controller(player.Id)?.PlayerPawn.Value is not { IsValid: true, Health: > 0, AbsOrigin: { } origin } pawn ||
            pawn.EntityHandle.Raw != player.AlivePawn || !Shape.Overlaps(floor, InfectionLiveNavigation.To3(origin), pawn.Collision.Maxs.Z))
            return false;
        // Reject touching through thin walls/steps even if the two bounding volumes overlap.
        var z = Math.Clamp(floor.Z + Shape.Height / 2, origin.Z + 1, origin.Z + Math.Max(1, pawn.Collision.Maxs.Z));
        return InfectionObjectTrace.ClearContact(new(origin.X, origin.Y, z),
            InfectionLiveNavigation.ToNative(floor + new Vector3(0, 0, 10)), pawn);
    }
}
