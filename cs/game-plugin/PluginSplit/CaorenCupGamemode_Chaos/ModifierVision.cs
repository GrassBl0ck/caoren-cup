using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Events;
using CounterStrikeSharp.API.Modules.Utils;
using Vec = System.Numerics.Vector3;

namespace CaorenCup.Gamemodes.Chaos;

internal sealed partial class ModifierRound
{
    private sealed partial class Life
    {
        public double FootReady, Focus;
        public uint Target;
    }
    private sealed class Sprite(CDynamicProp prop, double until)
    {
        public readonly CHandle<CDynamicProp> Model = new(prop.EntityHandle.Raw);
        public readonly HashSet<uint> Allowed = [];
        public readonly double Until = until;
        public CHandle<CDynamicProp>? Relay;
        public void Close()
        {
            if (Model.Value is { IsValid: true } model) model.Remove();
            if (Relay?.Value is { IsValid: true } relay) relay.Remove();
        }
    }

    private readonly Dictionary<uint, Sprite> _outlines = [];
    private readonly List<Sprite> _snapshots = [];
    private readonly List<Sprite> _shields = [];
    private readonly HashSet<uint> _thrown = [];
    private sealed record Dummy(Sprite Model, Sprite Label, Vec Feet, byte Team);
    private readonly List<Dummy> _dummies = [];
    private sealed record Trail(CHandle<CBeam> Left, CHandle<CBeam> Right, Vec Point, byte Team, double Until)
    {
        public readonly HashSet<uint> Allowed = [];
        public void Close()
        {
            if (Left.Value is { IsValid: true } left) left.Remove();
            if (Right.Value is { IsValid: true } right) right.Remove();
        }
    }
    private readonly List<Trail> _trails = [];
    private double _nextVision;

    private static CDynamicProp? Model(CCSPlayerPawn pawn, Vec at)
    {
        if (pawn.CBodyComponent?.SceneNode?.GetSkeletonInstance().ModelState.ModelName is not { Length: > 0 } name ||
            Utilities.CreateEntityByName<CDynamicProp>("prop_dynamic") is not { IsValid: true } model) return null;
        try
        {
            using var keys = new CEntityKeyValues();
            keys.SetString("model", name);
            keys.SetInt("solid", 0);
            keys.SetUInt("spawnflags", 256);
            model.DispatchSpawn(keys);
            model.Teleport(Native(at), new QAngle(0, pawn.EyeAngles.Y, 0), null);
            model.TakesDamage = false;
            return model;
        }
        catch
        {
            if (model.IsValid) model.Remove();
            throw;
        }
    }
    private static void Outline(CDynamicProp prop, System.Drawing.Color color)
    {
        prop.Render = System.Drawing.Color.FromArgb(1, 0, 0, 0);
        prop.Glow.GlowColorOverride = color;
        prop.Glow.GlowRange = 0;
        prop.Glow.GlowRangeMin = 0;
        prop.Glow.GlowTeam = -1;
        prop.Glow.GlowType = 3;
    }

    private static Sprite? Marker(CCSPlayerPawn target, bool live, double until)
    {
        if (Model(target, At(target)) is not { } prop) return null;
        var result = new Sprite(prop, until);
        try
        {
            Outline(prop, target.TeamNum == 2 ? System.Drawing.Color.Orange : System.Drawing.Color.SkyBlue);
            if (!live) return result;
            if (Model(target, At(target)) is not { } relay)
            {
                result.Close();
                return null;
            }
            result.Relay = new(relay.EntityHandle.Raw);
            relay.RenderMode = RenderMode_t.kRenderNone;
            relay.AcceptInput("FollowEntity", target, relay, "!activator");
            prop.AcceptInput("FollowEntity", relay, prop, "!activator");
            return result;
        }
        catch { result.Close(); throw; }
    }

    private void Shield(CCSPlayerPawn pawn, double until)
    {
        if (pawn.Health <= 0 || Model(pawn, At(pawn)) is not { } prop) return;
        _shields.Add(new(prop, until));
        prop.RenderMode = RenderMode_t.kRenderTransAlpha;
        prop.Render = System.Drawing.Color.FromArgb(120, 24, 125, 255);
        prop.AcceptInput("FollowEntity", pawn, prop, "!activator");
    }

    private void Capture(CCSPlayerController[] players)
    {
        foreach (var target in players)
        {
            var pawn = target.PlayerPawn.Value!;
            if (Marker(pawn, false, Now + 1.5) is not { } image) continue;
            _snapshots.Add(image);
            foreach (var viewer in players)
                if (viewer.TeamNum != target.TeamNum &&
                    Vec.DistanceSquared(At(pawn), At(viewer.PlayerPawn.Value!)) <= 1200 * 1200)
                    image.Allowed.Add(viewer.PlayerPawn.Raw);
        }
    }

    private void Decoy(CCSPlayerController p, Vec at)
    {
        if (!_thrown.Remove(p.PlayerPawn.Raw) || !_spent.Add((Key(p), "dummy"))) return;
        var pawn = p.PlayerPawn.Value!;
        if (Model(pawn, at) is not { } body) return;
        var model = new Sprite(body, Now + 5);
        if (Model(pawn, at) is not { } marker) { model.Close(); return; }
        var label = new Sprite(marker, Now + 5);
        _dummies.Add(new(model, label, at, p.TeamNum));
        Outline(marker, System.Drawing.Color.LimeGreen);
    }

    private void Impact(CCSPlayerController p, Vec point)
    {
        Vec eye = Eye(p.PlayerPawn.Value!);
        foreach (var dummy in _dummies)
        {
            if (dummy.Team == p.TeamNum || !ModifierRules.CrossesDummy(eye, point, dummy.Feet)) continue;
            dummy.Model.Close();
            dummy.Label.Close();
            _dummies.Remove(dummy);
            break;
        }
    }

    private void RemoveSight(uint raw)
    {
        if (_outlines.Remove(raw, out var current)) current.Close();
    }

    private static Vec Facing(CCSPlayerPawn pawn)
    {
        float yaw = pawn.EyeAngles.Y * MathF.PI / 180;
        float pitch = pawn.EyeAngles.X * MathF.PI / 180;
        return new(MathF.Cos(yaw) * MathF.Cos(pitch), MathF.Sin(yaw) * MathF.Cos(pitch), -MathF.Sin(pitch));
    }

    private static uint Focus(CCSPlayerController[] players, CCSPlayerController viewer)
    {
        var pawn = viewer.PlayerPawn.Value!;
        Vec origin = Eye(pawn), direction = Facing(pawn);
        float closest = float.MaxValue;
        uint selected = 0;
        foreach (var target in players)
        {
            if (target.TeamNum == viewer.TeamNum) continue;
            var feet = At(target.PlayerPawn.Value!);
            if (Vec.DistanceSquared(At(pawn), feet) > 750 * 750) continue;
            float along = Vec.Dot(feet + Vec.UnitZ * 36 - origin, direction);
            if (along <= 0 || along >= closest || !ModifierRules.CrossesDummy(origin, origin + direction * 800, feet)) continue;
            selected = target.PlayerPawn.Raw;
            closest = along;
        }
        return selected;
    }

    private void Vision(CCSPlayerController[] players)
    {
        if (Now < _nextVision) return;
        _nextVision = Has("T01") ? Now : Now + .1;
        Purge(_snapshots);
        Purge(_shields);
        for (int i = _dummies.Count - 1; i >= 0; i--)
        {
            var dummy = _dummies[i];
            if (Now >= dummy.Model.Until)
            {
                dummy.Model.Close();
                dummy.Label.Close();
                _dummies.RemoveAt(i);
            }
        }
        if (Has("T10")) Footprints(players);
        if (!Has("T01") && !Has("T07") && !Has("T11")) return;
        foreach (var old in _outlines.Keys.ToArray())
            if (!players.Any(p => p.PlayerPawn.Raw == old)) RemoveSight(old);
        foreach (var image in _outlines.Values) image.Allowed.Clear();
        foreach (var viewer in players)
        {
            var v = State(viewer);
            if (Has("T01"))
            {
                uint target = Focus(players, viewer);
                if (v.Target != target) { v.Target = target; v.Focus = Now; }
                if (target == 0 || Now - v.Focus < .25) continue;
            }
            foreach (var target in players)
            {
                if (target.TeamNum == viewer.TeamNum) continue;
                uint raw = target.PlayerPawn.Raw;
                if (Has("T01") && v.Target != raw || Has("T11") && State(target).Revealed <= Now) continue;
                int range = Has("T01") ? 750 : Has("T07") ? 300 : 600;
                if (Vec.DistanceSquared(At(viewer.PlayerPawn.Value!), At(target.PlayerPawn.Value!)) > range * range)
                    continue;
                if (!_outlines.TryGetValue(raw, out var image))
                {
                    if (Marker(target.PlayerPawn.Value!, true, double.PositiveInfinity) is not { } marker) continue;
                    _outlines.Add(raw, image = marker);
                }
                image.Allowed.Add(viewer.PlayerPawn.Raw);
            }
        }
    }

    private void Purge(List<Sprite> sprites)
    {
        for (int i = sprites.Count - 1; i >= 0; i--)
        {
            var sprite = sprites[i];
            if (Now < sprite.Until && sprite.Model.Value is { IsValid: true }) continue;
            sprite.Close();
            sprites.RemoveAt(i);
        }
    }

    private static CHandle<CBeam> Foot(Vec point, Vec forward)
    {
        if (Utilities.CreateEntityByName<CBeam>("beam") is not { IsValid: true } beam) return new(uint.MaxValue);
        beam.Render = System.Drawing.Color.Gold;
        beam.Width = 3;
        beam.EndWidth = 5;
        beam.Teleport(Native(point - forward * 5));
        var end = point + forward * 5;
        beam.EndPos.X = end.X;
        beam.EndPos.Y = end.Y;
        beam.EndPos.Z = end.Z;
        beam.BeamType = BeamType_t.BEAM_POINTS;
        beam.RenderMode = RenderMode_t.kRenderTransAlpha;
        beam.DispatchSpawn();
        beam.Damage = 0;
        beam.TurnedOff = false;
        return new(beam.EntityHandle.Raw);
    }

    private void Footprints(CCSPlayerController[] players)
    {
        for (int i = _trails.Count - 1; i >= 0; i--)
        {
            if (_trails[i].Until > Now) continue;
            _trails[i].Close();
            _trails.RemoveAt(i);
        }
        foreach (var p in players)
        {
            var life = State(p);
            var pawn = p.PlayerPawn.Value!;
            var velocity = VectorOf(pawn.AbsVelocity) with { Z = 0 };
            if (life.FootReady > Now || !Ground(pawn) || velocity.Length() < 10 ||
                pawn.IsWalking || (p.Buttons & PlayerButtons.Duck) != 0) continue;
            life.FootReady = Now + .4;
            var center = At(pawn) + Vec.UnitZ * 2;
            var forward = Vec.Normalize(velocity);
            var step = Vec.Cross(forward, Vec.UnitZ) * 5;
            _trails.Add(new(Foot(center + step, forward), Foot(center - step, forward), center, p.TeamNum, Now + 3));
        }
        foreach (var trail in _trails)
        {
            trail.Allowed.Clear();
            foreach (var p in players)
            {
                if (trail.Team == p.TeamNum || Vec.DistanceSquared(At(p.PlayerPawn.Value!), trail.Point) > 450 * 450) continue;
                var pawn = p.PlayerPawn.Value!;
                var eye = Native(Eye(pawn));
                var to = Native(trail.Point);
                var trace = Trace.TraceEndShape(eye, to, pawn);
                if (!trace.IsAllSolid && trace.Fraction >= .99f && !CaorenCupSmokeCoverage.Obscures(eye, to))
                    trail.Allowed.Add(p.PlayerPawn.Raw);
            }
        }
    }

    private static void Send(CCheckTransmitInfo info, CBaseEntity? entity, bool visible)
    {
        if (entity is not { IsValid: true }) return;
        if (visible) info.TransmitEntities.Add(entity);
        else
        {
            info.TransmitEntities.Remove(entity.Index);
            if (!info.TransmitAlways.Equals(default(CFixedBitVecBase))) info.TransmitAlways.Remove(entity.Index);
        }
    }

    internal override void Transmit(CCheckTransmitInfoList list)
    {
        if (_closed || _trails.Count + _dummies.Count + _snapshots.Count + _outlines.Count == 0) return;
        foreach (var (info, viewer) in list)
        {
            uint pawn = Alive(viewer) ? viewer!.PlayerPawn.Raw : 0;
            foreach (var marker in _outlines.Values)
            {
                bool show = marker.Allowed.Contains(pawn);
                Send(info, marker.Model.Value, show);
                Send(info, marker.Relay?.Value, show);
            }
            foreach (var echo in _snapshots) Send(info, echo.Model.Value, echo.Allowed.Contains(pawn));
            foreach (var dummy in _dummies) Send(info, dummy.Label.Model.Value,
                viewer is { IsValid: true } && viewer.TeamNum == dummy.Team);
            foreach (var trail in _trails)
            {
                bool show = trail.Allowed.Contains(pawn);
                Send(info, trail.Left.Value, show);
                Send(info, trail.Right.Value, show);
            }
        }
    }

    private void ClearVision()
    {
        foreach (var trail in _trails) trail.Close();
        foreach (var dummy in _dummies) { dummy.Model.Close(); dummy.Label.Close(); }
        foreach (var sprite in _outlines.Values.Concat(_snapshots).Concat(_shields)) sprite.Close();
        _trails.Clear();
        _dummies.Clear();
        _outlines.Clear();
        _snapshots.Clear();
        _shields.Clear();
    }
}
