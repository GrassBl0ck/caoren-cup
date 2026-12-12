using System.Drawing;
using Vector3 = System.Numerics.Vector3;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Gamemodes.Infection;

// Shared by the supply/marker visuals, not used to draw territory walls.
internal readonly record struct CurtainBand(Vector3 Start, Vector3 End, Color Color);
internal readonly record struct CurtainFace(Vector3 Origin, float Yaw, InfectionTerritorySide Color);

internal static class InfectionCurtainGeometry
{
    internal static CurtainFace[] MakeFaces(Vector3 first, Vector3 second,
        InfectionTerritorySide firstSide, InfectionTerritorySide secondSide)
    {
        if (firstSide == secondSide || !Finite(first) || !Finite(second) || Math.Abs(first.Z - second.Z) > 48)
            return [];

        var axis = new Vector3(second.X - first.X, second.Y - first.Y, 0);
        if (!Finite(axis) || axis.LengthSquared() < 1) return [];
        axis = Vector3.Normalize(axis);
        var center = first + (second - first) / 2 + Vector3.UnitZ;
        return
        [
            // Each fixed face points into the viewer's region and uses the far region's color.
            new(center - axis, Yaw(-axis), secondSide),
            new(center + axis, Yaw(axis), firstSide),
        ];
    }

    private static float Yaw(Vector3 orientation) => MathF.Atan2(orientation.Y, orientation.X) * 180 / MathF.PI;
    private static bool Finite(Vector3 p) => float.IsFinite(p.X) && float.IsFinite(p.Y) && float.IsFinite(p.Z);
}

internal sealed class InfectionCurtainEntities(Action<string, Exception> logFailure)
{
    private readonly Dictionary<int, List<CHandle<CDynamicProp>>> _edges = [];
    private bool _wallCreationUnavailable;

    internal static string Model(InfectionTerritorySide color) => color switch
    {
        InfectionTerritorySide.T => "models/caoren/infection/territory_wall.vmdl",
        InfectionTerritorySide.CT => "models/caoren/infection/territory_wall_green.vmdl",
        InfectionTerritorySide.Neutral => "models/caoren/infection/territory_wall_gray.vmdl",
        _ => throw new ArgumentOutOfRangeException(nameof(color)),
    };

    internal static void CreateFace(CurtainFace face, List<CHandle<CDynamicProp>> owned)
    {
        if (Utilities.CreateEntityByName<CDynamicProp>("prop_dynamic") is not { IsValid: true } entity)
            throw new InvalidOperationException("无法创建领地光幕。");

        owned.Add(new(entity.EntityHandle.Raw)); // Track before entering native spawn or networking.
        var model = Model(face.Color);
        using var keys = new CEntityKeyValues();
        keys.SetString("model", model);
        keys.SetInt("solid", 0);
        keys.SetUInt("spawnflags", 256);
        entity.DispatchSpawn(keys);
        if (entity is not { IsValid: true, Collision: { } collision } ||
            entity.CBodyComponent?.SceneNode?.GetSkeletonInstance().ModelState.ModelName != model)
            throw new InvalidOperationException("领地光幕模型未载入。");

        collision.SolidType = SolidType_t.SOLID_NONE;
        collision.EnablePhysics = 0;
        entity.TakesDamage = false;
        if (collision.SolidType != SolidType_t.SOLID_NONE || collision.EnablePhysics != 0)
            throw new InvalidOperationException("领地光幕碰撞未关闭。");

        entity.Teleport(InfectionLiveNavigation.ToNative(face.Origin), new QAngle(0, face.Yaw, 0), null);
    }

    internal void Set(int portal, IReadOnlyList<CurtainFace> faces)
    {
        if (_edges.TryGetValue(portal, out var current))
        {
            RemoveFaces(current);
            _edges.Remove(portal);
        }

        if (faces.Count == 0 || _wallCreationUnavailable) return;
        var owned = new List<CHandle<CDynamicProp>>(faces.Count);
        _edges.Add(portal, owned);
        try
        {
            foreach (var face in faces) CreateFace(face, owned);
        }
        catch (Exception error)
        {
            _wallCreationUnavailable = true;
            RemoveFaces(owned);
            _edges.Remove(portal);
            logFailure($"领地光幕资源未载入或创建失败（边界 {portal}）；保留领地和复活规则", error);
        }
    }

    internal void ClearAll()
    {
        List<Exception> failures = [];
        foreach (var (portal, faces) in _edges.ToArray())
        {
            try
            {
                RemoveFaces(faces);
                _edges.Remove(portal);
            }
            catch (Exception error)
            {
                failures.Add(error);
            }
        }
        _wallCreationUnavailable = false;
        if (failures.Count != 0) throw new AggregateException("领地光幕仍需清理。", failures);
    }

    internal static void RemoveFaces(List<CHandle<CDynamicProp>> faces)
    {
        for (var i = faces.Count - 1; i >= 0; i--)
        {
            if (faces[i].Value is { IsValid: true } entity) entity.Remove();
            faces.RemoveAt(i);
        }
    }
}
