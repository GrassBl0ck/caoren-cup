using System.Drawing;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Vec = System.Numerics.Vector3;

namespace CaorenCup.Gamemodes.Chaos;

public sealed partial class ChaosPlugin
{
    private sealed partial class Festival
    {
        private sealed record Line(CHandle<CBeam> Handle, double Expires, uint Reader, int Team, uint Except);
        private readonly List<Line> lines = [];
        private void Stroke(Vec from, Vec to, Color color, float width, double expires, uint reader = 0, int teamOnly = 0, uint except = 0)
        {
            if (lines.Count >= 420 || Utilities.CreateEntityByName<CBeam>("beam") is not { IsValid: true } beam) return;
            lines.Add(new(new(beam.EntityHandle.Raw), expires, reader, teamOnly, except));
            beam.Render = color;
            beam.Width = width;
            beam.EndWidth = id == 13 && width >= 5 ? width * .45f : width;
            beam.Teleport(Native(from));
            beam.EndPos.X = to.X;
            beam.EndPos.Y = to.Y;
            beam.EndPos.Z = to.Z;
            beam.BeamType = BeamType_t.BEAM_POINTS;
            beam.RenderMode = RenderMode_t.kRenderTransAlpha;
            beam.DispatchSpawn();
            beam.Damage = 0;
            beam.TurnedOff = false;
            if (beam.Collision is { } collision) collision.SolidType = SolidType_t.SOLID_NONE;
        }
        private void Ring(Vec pos, float radius, Color color, double duration, uint reader = 0, int teamOnly = 0, uint except = 0)
        {
            var prev = pos + Vec.UnitX * radius;
            for (int i = 1; i <= 10; i++)
            {
                float angle = i * MathF.Tau / 10;
                var next = pos + new Vec(MathF.Cos(angle), MathF.Sin(angle), 0) * radius;
                Stroke(prev, next, color, 2, Now + duration, reader, teamOnly, except);
                prev = next;
            }
        }
        private void MarkGaze(CCSPlayerController target, Vec source, double expires)
        {
            // The target is rooted. Draw once, facing the caster, not once per frame.
            var center = Position(target) + Vec.UnitZ * 90;
            var side = Vec.Cross(Vec.UnitZ, source - center);
            side = side.LengthSquared() < .01f ? Vec.UnitX : Vec.Normalize(side);
            var key = target.EntityHandle.Raw;
            var color = Color.FromArgb(220, 190, 119, 255);
            foreach (int sign in new[] { -1, 1 })
            {
                var corner = center + side * (sign * 10);
                foreach (int vertical in new[] { -1, 1 })
                {
                    var mid = center + side * (sign * 5) + Vec.UnitZ * (vertical * 3.5f);
                    Stroke(corner, mid, color, 1.3f, expires, except: key);
                    Stroke(mid, center + Vec.UnitZ * (vertical * 4.5f), color, 1.3f, expires, except: key);
                }
            }
            Stroke(center - Vec.UnitZ * 1.6f, center + Vec.UnitZ * 1.6f, Color.Lavender, 3, expires, except: key);
            Ring(center - Vec.UnitZ * 9, 10, Color.FromArgb(110, 155, 88, 255), expires - Now, except: key);
        }
        private void ExpireLines(double now)
        {
            for (int i = lines.Count - 1; i >= 0; i--)
            {
                var line = lines[i];
                bool released = line.Except != 0 && (id == 11 && motion.GetValueOrDefault(line.Except)?.Controlled != true
                    || id == 7 && motion.GetValueOrDefault(line.Except)?.Frozen != true);
                if (!released && line.Expires > now) continue;
                lines[i].Handle.Value?.Remove();
                lines.RemoveAt(i);
            }
        }
        public void Filter(CCheckTransmitInfo info, CCSPlayerController observer)
        {
            if (id == 16) Send(info, observer);
            if (id is not (7 or 11 or 13 or 14 or 15) || lines.Count == 0) return;
            bool always = !info.TransmitAlways.Equals(default(CFixedBitVecBase));
            // A transmission batch has one recipient. Private previews do not need a team lookup.
            uint recipient = observer.EntityHandle.Raw;
            int? team = null;
            foreach (var line in lines)
            {
                if (line.Except != recipient && (line.Reader == 0 || line.Reader == recipient) &&
                    (line.Team == 0 || line.Team == (team ??= observer.TeamNum))) continue;
                if (line.Handle.Value is not { IsValid: true } beam) continue;
                info.TransmitEntities.Remove(beam.Index);
                if (always) info.TransmitAlways.Remove(beam.Index);
            }
        }
        private void ClearPreview(Motion m)
        {
            foreach (var line in m.PreviewLines)
                if (lines.Remove(line)) line.Handle.Value?.Remove();
            m.PreviewLines.Clear();
        }
        private void Preview(CCSPlayerController p, Motion m, BoardExclusions? batch = null)
        {
            var pawn = p.PlayerPawn.Value!;
            ClearPreview(m);
            int first = lines.Count;
            var pos = Site(p, m.Half, out m.SiteFailure, batch: batch);
            m.SiteValid = pos.HasValue;
            var point = pos ?? Eye(p) + Aim(pawn) * 150;
            var dir = Facing(pawn);
            m.PreviewPoint = point;
            m.PreviewForward = dir;
            var extent = new Vec(dir.Y, -dir.X, 0) * (m.Half ? 100 : 80);
            var up = Vec.UnitZ * (m.Half ? 42 : 96);
            var color = pos == null ? Color.OrangeRed : Color.LimeGreen;
            Vec[] corners = [point - extent, point + extent, point + extent + up, point - extent + up];
            for (int i = 0; i < 4; i++) Stroke(corners[i], corners[(i + 1) % 4], color, 2, Now + .18, p.EntityHandle.Raw);
            m.PreviewLines.AddRange(lines.Skip(first));
            if (m.PreviewLines.Count != 4) { m.SiteValid = false; m.SiteFailure = "预览未就绪"; }
        }
        private void Footprint(CCSPlayerController p, Motion m, Vec pos, Vec velocity, double now)
        {
            velocity.Z = 0;
            if (velocity.Length() < 1) return;
            var forward = Vec.Normalize(velocity);
            var side = new Vec(forward.Y, -forward.X, 0);
            m.Left = !m.Left;
            var center = pos + side * (m.Left ? 5 : -5) + Vec.UnitZ * 2;
            var f = new Print(p.EntityHandle.Raw, p.TeamNum, pos, now);
            prints.Add(f);
            Stroke(center - forward * 6, center + forward * 6, Color.LightGray, 5, now + .6);
            f.Center = center;
            f.Direction = forward;
        }
        private void UpdatePrints(double now)
        {
            foreach (var f in prints)
            {
                if (now - f.Born < .6) continue;
                if (f.Mark != null)
                {
                    if (now - f.Born >= 4.6 && Server.TickCount % 6 == 0)
                    {
                        int alpha = Math.Clamp((int)((5.6 - now + f.Born) * 255), 0, 255);
                        foreach (var handle in new[] { f.Mark, f.Opposing })
                            if (handle?.Value is { IsValid: true } beam)
                            {
                                beam.Render = Color.FromArgb(alpha, beam.Render);
                                Utilities.SetStateChanged(beam, "CBaseModelEntity", "m_clrRender");
                            }
                    }
                    continue;
                }
                int before = lines.Count;
                Stroke(f.Center + f.Direction * 8, f.Center - f.Direction * 4, Color.Cyan, 8, f.Born + 5.6, teamOnly: f.Team);
                if (lines.Count > before) f.Mark = lines[^1].Handle;
                Stroke(f.Center + f.Direction * 8, f.Center - f.Direction * 4, Color.OrangeRed, 8, f.Born + 5.6, teamOnly: 5 - f.Team);
                if (lines.Count > before + 1) f.Opposing = lines[^1].Handle;
            }
        }
    }
}
