using System.Drawing;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Vec = System.Numerics.Vector3;

namespace CaorenCup.Gamemodes.Chaos;

internal readonly record struct BladeWall(float Fraction, Vec Normal);
internal readonly record struct BladeTarget(uint Pawn, Vec Min, Vec Max);
internal readonly record struct BladeSegment(Vec From, Vec To, int Bounce, bool Impact);
internal readonly record struct BladeHit(uint Pawn, Vec Position, int Bounce);

internal sealed class BladeFlight(Vec origin, Vec direction, float range, bool gold)
{
    internal const float Speed = 1600;
    private Vec _point = origin;
    private Vec _direction = Vec.Normalize(direction);
    private float _remaining = range;
    private int _bounces;
    private readonly HashSet<uint> _hit = [];
    public bool Done => _remaining <= .001f;

    // Intersect the swept segment, not the final point. A fast projectile can cross
    // a crouched player in a single frame. World collision always clips the segment first.
    private static float? Contact(Vec origin, Vec direction, float distance, BladeTarget target)
    {
        float enter = 0, exit = distance;
        for (int i = 0; i < 3; i++)
        {
            float min = target.Min[i] - origin[i] - 3;
            float max = target.Max[i] - origin[i] + 3;
            if (Math.Abs(direction[i]) < .0001f)
            {
                if (min > 0 || max < 0) return null;
                continue;
            }
            float a = min / direction[i], b = max / direction[i];
            enter = Math.Max(enter, Math.Min(a, b));
            exit = Math.Min(exit, Math.Max(a, b));
            if (enter > exit) return null;
        }
        return enter;
    }

    internal void Advance(float distance, Func<Vec, Vec, BladeWall> trace, IReadOnlyList<BladeTarget> targets,
        Action<BladeSegment> draw, Action<BladeHit> damage)
    {
        while (!Done && distance > .001f)
        {
            float step = Math.Min(distance, _remaining);
            var wall = trace(_point, _point + _direction * step);
            float length = step * Math.Clamp(wall.Fraction, 0, 1);
            var hits = new List<(uint Pawn, float Travel)>();
            foreach (var target in targets)
                if (!_hit.Contains(target.Pawn) && Contact(_point, _direction, length, target) is { } travel)
                    hits.Add((target.Pawn, travel));
            hits.Sort((a, b) => a.Travel.CompareTo(b.Travel));
            if (!gold && hits.Count > 0) length = hits[0].Travel;
            var end = _point + _direction * length;
            draw(new(_point, end, _bounces, wall.Fraction < 1 || hits.Count > 0));
            foreach (var hit in hits)
            {
                if (!_hit.Add(hit.Pawn)) continue;
                damage(new(hit.Pawn, _point + _direction * hit.Travel, _bounces));
                if (!gold) { _remaining = 0; return; }
            }
            distance -= length;
            _remaining -= length;
            _point = end;
            if (wall.Fraction >= 1) return;
            if (!gold || _bounces >= 3 || !float.IsFinite(wall.Normal.LengthSquared()) || wall.Normal.LengthSquared() < .5f)
            {
                _remaining = 0;
                return;
            }
            _direction = Vec.Reflect(_direction, Vec.Normalize(wall.Normal));
            _bounces++;
            float gap = Math.Min(.25f, _remaining);
            _point += _direction * gap;
            _remaining -= gap;
            distance -= gap;
        }
    }
}

internal sealed class BladeScene(ChaosContext context)
{
    private sealed record Wave(CHandle<CCSPlayerController> Owner, byte Team, BladeFlight Flight,
        int Damage, Color Tint, double Last, int Id, bool Gold, bool Oxygen);
    private int _nextWave;
    private readonly List<Wave> _waves = [];
    private readonly List<(CHandle<CBeam> Beam, double End)> _lines = [];
    internal static Vec Point(Vector v) => new(v.X, v.Y, v.Z);
    internal static Vector Native(Vec v) => new(v.X, v.Y, v.Z);
    internal static Vec Aim(QAngle angles)
    {
        float pitch = angles.X * MathF.PI / 180, yaw = angles.Y * MathF.PI / 180;
        return new(MathF.Cos(pitch) * MathF.Cos(yaw), MathF.Cos(pitch) * MathF.Sin(yaw), -MathF.Sin(pitch));
    }

    internal void Cast(CCSPlayerController owner, int damage, float range, int charge = -1)
    {
        if (!context.Playing || owner.PlayerPawn.Value is not { IsValid: true, AbsOrigin: { } feet } pawn) return;
        var origin = Point(feet) + Vec.UnitZ * (pawn.ViewOffset.Z - 4);
        var tint = charge switch
        {
            0 => Color.White, 1 => Color.DeepSkyBlue, 2 => Color.MediumPurple, 3 => Color.Gold,
            _ => damage >= 40 ? Color.Orange : Color.Cyan
        };
        context.Evidence.Add(owner, "blade");
        _waves.Add(new(new(owner.EntityHandle.Raw), owner.TeamNum,
            new BladeFlight(origin, Aim(pawn.EyeAngles), range, charge == 3), damage, tint, context.Time,
            ++_nextWave, charge == 3, context.Evidence.InOxygen?.Invoke(owner) == true));
    }

    private static BladeWall TraceWall(Vec from, Vec to)
    {
        var result = Trace.TraceEndShape(Native(from), Native(to), null, new TraceOptions
        {
            InteractsWith = Masks.Shot, InteractsExclude = Contents.Player | Contents.Hitbox | Contents.Npc
        });
        return result.IsAllSolid ? new(0, default) : new(result.Fraction, Point(result.Normal));
    }

    internal void Tick()
    {
        double now = context.Time;
        for (int i = _lines.Count - 1; i >= 0; i--)
        {
            if (now < _lines[i].End) continue;
            if (_lines[i].Beam.Value is { IsValid: true } beam) beam.Remove();
            _lines.RemoveAt(i);
        }
        if (_waves.Count == 0 || !context.Playing) return;
        var targets = Utilities.GetPlayers().Where(p => p.IsValid && p.PawnIsAlive && p.TeamNum is 2 or 3).ToArray();
        for (int i = _waves.Count - 1; i >= 0 && context.Playing; i--)
        {
            var wave = _waves[i];
            if (wave.Owner.Value is not { IsValid: true } owner || owner.TeamNum != wave.Team)
            {
                _waves.RemoveAt(i);
                continue;
            }
            float dt = (float)(now - wave.Last);
            if (dt < .015f) continue;
            _waves[i] = wave with { Last = now };
            var boxes = new List<BladeTarget>();
            foreach (var target in targets)
            {
                if (target.TeamNum == wave.Team || target.PlayerPawn.Value is not { IsValid: true, AbsOrigin: { } feet } pawn) continue;
                boxes.Add(new(pawn.EntityHandle.Raw, Point(feet) + Point(pawn.Collision.Mins),
                    Point(feet) + Point(pawn.Collision.Maxs)));
            }
            wave.Flight.Advance(dt * BladeFlight.Speed, TraceWall, boxes,
                part => Draw(part, wave.Tint, wave.Damage),
                hit =>
                {
                    if (!context.Playing || new CHandle<CCSPlayerPawn>(hit.Pawn).Value is not { IsValid: true, Health: > 0 } victim) return;
                    Flash(hit.Position, wave.Tint);
                    context.Hit(owner, victim, wave.Damage, hit.Bounce > 0,
                        new("blade", wave.Id, hit.Bounce, wave.Gold, wave.Oxygen));
                });
            if (wave.Flight.Done && i < _waves.Count) _waves.RemoveAt(i);
        }
    }

    private void Draw(BladeSegment part, Color tint, int damage)
    {
        var delta = part.To - part.From;
        if (delta.LengthSquared() < .01f) return;
        var forward = Vec.Normalize(delta);
        var side = Vec.Cross(forward, Vec.UnitZ);
        if (side.LengthSquared() < .01f) side = Vec.UnitX;
        else side = Vec.Normalize(side);
        // One swept contact produces both the trail and the bright leading crescent.
        // Keep the arc behind the impact plane, never in the next reflected segment.
        bool charged = tint == Color.Gold || tint == Color.MediumPurple;
        float thickness = damage >= 40 ? 3 : 2;
        var rear = part.To - forward * Math.Min(9, delta.Length());
        Stroke(part.From, part.To, Color.FromArgb(145, tint), charged ? 3 : 1, .07);
        for (int sign = -1; sign <= 1; sign += 2)
        {
            var shoulder = part.To - forward * 2 + side * sign * 9;
            var tip = rear + side * sign * 16;
            Stroke(shoulder, part.To, tint, thickness + 1, .04);
            Stroke(tip, shoulder, tint, thickness, .04);
            if (charged) Stroke(tip - forward * 3, part.To - forward * 4,
                Color.FromArgb(170, tint), tint == Color.Gold ? 3 : 1, .06);
        }
        if (part.Impact) Flash(part.To, tint);
    }

    private void Flash(Vec at, Color tint)
    {
        Stroke(at - Vec.UnitZ * 8, at + Vec.UnitZ * 8, tint, 5, .12);
        Stroke(at - Vec.UnitX * 8, at + Vec.UnitX * 8, tint, 5, .12);
    }

    internal void Stroke(Vec from, Vec to, Color tint, float width, double duration)
    {
        if (_lines.Count >= 384 || Utilities.CreateEntityByName<CBeam>("beam") is not { IsValid: true } beam) return;
        _lines.Add((new(beam.EntityHandle.Raw), context.Time + duration));
        beam.Teleport(Native(from));
        beam.EndPos.X = to.X;
        beam.EndPos.Y = to.Y;
        beam.EndPos.Z = to.Z;
        beam.Render = tint;
        beam.Width = beam.EndWidth = width;
        beam.BeamType = BeamType_t.BEAM_POINTS;
        beam.RenderMode = RenderMode_t.kRenderTransAlpha;
        beam.DispatchSpawn();
        beam.Damage = 0;
        beam.TurnedOff = false;
        beam.Collision.SolidType = SolidType_t.SOLID_NONE;
    }

    internal void Clear()
    {
        _waves.Clear();
        foreach (var line in _lines)
            if (line.Beam.Value is { IsValid: true } beam) beam.Remove();
        _lines.Clear();
    }
}
