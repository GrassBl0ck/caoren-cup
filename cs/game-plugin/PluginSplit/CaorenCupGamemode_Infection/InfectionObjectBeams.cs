using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Gamemodes.Infection;

// Only owns neutral box/charge beams. R24's curtain manager still owns all map borders.
internal sealed class InfectionObjectBeams(Action<string, Exception> report)
{
    private readonly Dictionary<string, List<CHandle<CBeam>>> _objects = new(StringComparer.Ordinal);

    internal void Set(string id, IReadOnlyList<CurtainBand> bands)
    {
        Clear(id);
        var handles = new List<CHandle<CBeam>>(bands.Count);
        _objects.Add(id, handles);
        try
        {
            foreach (var band in bands)
            {
                if (Utilities.CreateEntityByName<CBeam>("beam") is not { IsValid: true } beam)
                    throw new InvalidOperationException("无法创建生化道具光束。");
                handles.Add(new(beam.EntityHandle.Raw)); // Own it before any fallible native write.
                beam.Render = band.Color;
                beam.Width = beam.EndWidth = 4f;
                beam.Teleport(InfectionLiveNavigation.ToNative(band.Start));
                beam.EndPos.X = band.End.X;
                beam.EndPos.Y = band.End.Y;
                beam.EndPos.Z = band.End.Z;
                beam.BeamType = BeamType_t.BEAM_POINTS;
                beam.RenderMode = RenderMode_t.kRenderTransAlpha;
                beam.DispatchSpawn();
                beam.Damage = 0;
                beam.TurnedOff = false;
                if (beam.Collision is { } collision) collision.SolidType = SolidType_t.SOLID_NONE;
            }
        }
        catch (Exception error)
        {
            report(id, error);
            Clear(id);
            throw;
        }
    }

    internal CBeam? FirstLive(string id) => _objects.TryGetValue(id, out var handles) && handles.Count > 0 &&
        handles.All(handle => Resolve(handle) is not null) ? Resolve(handles[0]) : null;

    internal void Clear(string id)
    {
        if (_objects.TryGetValue(id, out var handles) && !Remove(id, handles))
            throw new InvalidOperationException($"生化道具 {id} 尚未完全清理。");
    }

    internal void ClearAll()
    {
        foreach (var (id, handles) in _objects.ToArray()) Remove(id, handles);
        if (_objects.Count > 0) throw new InvalidOperationException("仍有生化道具需要清理。");
    }

    private bool Remove(string id, List<CHandle<CBeam>> handles)
    {
        for (int i = handles.Count - 1; i >= 0; i--)
        {
            try
            {
                Resolve(handles[i])?.Remove();
                handles.RemoveAt(i);
            }
            catch (Exception error) { report(id, error); }
        }
        if (handles.Count != 0) return false;
        _objects.Remove(id);
        return true;
    }

    private static CBeam? Resolve(CHandle<CBeam> handle) => handle.Value is { IsValid: true } beam &&
        beam.EntityHandle.Raw == handle.Raw ? beam : null;
}
