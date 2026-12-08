using System.Drawing;
using Vector3 = System.Numerics.Vector3;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Gamemodes.Infection;

internal readonly record struct CurtainBand(Vector3 Start, Vector3 End, Color Color);

internal static class InfectionCurtainGeometry
{
    private static readonly Color InfectedColor = Color.FromArgb(160, 255, 73, 81);
    private static readonly Color GuardColor = Color.FromArgb(150, 64, 220, 141);

    internal static IReadOnlyList<CurtainBand> MakeBands(Vector3 first, Vector3 second, bool firstRed, bool secondRed, float width)
    {
        if (firstRed == secondRed || !Finite(first) || !Finite(second) ||
            !float.IsFinite(width) || width < 24 || width > 192 || Math.Abs(first.Z - second.Z) > 48)
            return Array.Empty<CurtainBand>();

        var axis = new Vector3(second.X - first.X, second.Y - first.Y, 0);
        if (axis.LengthSquared() < 1) return Array.Empty<CurtainBand>();
        axis = Vector3.Normalize(axis);
        var rail = new Vector3(-axis.Y, axis.X, 0) * (width / 2);
        var center = (first + second) / 2;
        return new[]
        {
            Make(firstRed, -2, 14), Make(firstRed, -2, 42), Make(firstRed, -2, 71),
            Make(secondRed, 2, 14), Make(secondRed, 2, 42), Make(secondRed, 2, 71),
        };

        CurtainBand Make(bool red, float inset, float height)
        {
            var middle = center + axis * inset + Vector3.UnitZ * height;
            return new CurtainBand(middle - rail, middle + rail, red ? InfectedColor : GuardColor);
        }
    }

    private static bool Finite(Vector3 v)
        => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}

// Pass-through cosmetic beams only; never spawns a physics prop or modifies a map entity.
internal sealed class InfectionCurtainEntities
{
    private readonly Dictionary<string, List<CHandle<CBeam>>> _edges = new(StringComparer.Ordinal);
    private readonly Action<string, Exception> _logFailure;

    internal InfectionCurtainEntities(Action<string, Exception> logFailure) => _logFailure = logFailure;

    // Called only when this adjacency changes faction; an unchanged contest does not repaint.
    internal void Set(string id, IReadOnlyList<CurtainBand> bands)
    {
        Clear(id);
        if (bands.Count == 0) return;
        var created = new List<CHandle<CBeam>>(bands.Count);
        try
        {
            foreach (var band in bands)
            {
                var entity = Utilities.CreateEntityByName<CBeam>("beam");
                if (entity is not { IsValid: true }) throw new InvalidOperationException("无法创建生化边界光带。");
                created.Add(new CHandle<CBeam>(entity.EntityHandle.Raw));
                entity.Render = band.Color;
                entity.Width = 4f;
                entity.EndWidth = 4f;
                entity.Teleport(new Vector(band.Start.X, band.Start.Y, band.Start.Z));
                entity.EndPos.X = band.End.X;
                entity.EndPos.Y = band.End.Y;
                entity.EndPos.Z = band.End.Z;
                entity.BeamType = BeamType_t.BEAM_POINTS;
                entity.RenderMode = RenderMode_t.kRenderTransAlpha;
                entity.DispatchSpawn();
                entity.Damage = 0;
                entity.TurnedOff = false;
                if (entity.Collision is { } collision) collision.SolidType = SolidType_t.SOLID_NONE;
            }
            _edges.Add(id, created);
        }
        catch (Exception error)
        {
            Remove(id, created);
            if (created.Count > 0) _edges[id] = created;
            _logFailure(id, error);
            throw;
        }
    }

    internal void Clear(string id)
    {
        if (!_edges.TryGetValue(id, out var handles)) return;
        Remove(id, handles);
        if (handles.Count != 0) throw new InvalidOperationException($"生化边界 {id} 尚未完全清理。");
        _edges.Remove(id);
    }

    internal void ClearAll()
    {
        foreach (var id in _edges.Keys.ToArray())
        {
            var handles = _edges[id];
            Remove(id, handles);
            if (handles.Count == 0) _edges.Remove(id);
        }
        if (_edges.Count > 0) throw new InvalidOperationException("仍有生化边界需要清理。");
    }

    private void Remove(string id, List<CHandle<CBeam>> handles)
    {
        for (var i = handles.Count - 1; i >= 0; i--)
        {
            try
            {
                if (handles[i].Value is { IsValid: true } beam) beam.Remove();
                handles.RemoveAt(i);
            }
            catch (Exception error)
            {
                _logFailure(id, error);
            }
        }
    }
}
