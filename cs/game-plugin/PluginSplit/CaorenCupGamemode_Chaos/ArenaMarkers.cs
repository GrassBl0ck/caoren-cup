using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using System.Drawing;
using Vec = System.Numerics.Vector3;

namespace CaorenCup.Gamemodes.Chaos;

internal sealed partial class ArenaRound
{
    private sealed record Glow(uint Pawn, CDynamicProp Relay, CDynamicProp Outline);
    private readonly Dictionary<uint, Glow> outlines = [];
    private readonly Dictionary<uint, CDynamicProp[]> crowns = [];
    private readonly List<(CHandle<CBeam> Beam, double Until)> lines = [];
    private readonly Dictionary<uint, (Color Old, Color Applied)> colors = [];
    private double nextMarker;

    private void ChooseKings(CCSPlayerController[] living)
    {
        for (int side = 2; side <= 3; side++)
        {
            if (rulers[side] != 0 && living.Any(p => p.TeamNum == side && Key(p) == rulers[side])) continue;
            rulers[side] = 0;
            var available = living.Where(p => p.TeamNum == side && lives.ContainsKey(Key(p))).ToArray();
            if (available.Length == 0) continue;
            var eligible = available.Where(p => !crowned.Contains(Identity(p))).ToArray();
            if (eligible.Length == 0)
            {
                // Wait for a guard who has not served yet, even if currently in the respawn queue.
                var team = Utilities.GetPlayers().Where(p => Participant(p) && p.TeamNum == side).ToArray();
                if (team.Any(p => !crowned.Contains(Identity(p)))) continue;
                foreach (var member in team) crowned.Remove(Identity(member));
                eligible = available;
            }
            var king = eligible[System.Random.Shared.Next(eligible.Length)];
            rulers[side] = Key(king);
            crowned.Add(Identity(king));
            SetBody(king, lives[Key(king)], true);
            if (context.Evidence.Row(king) is { } row) context.Evidence.Crown(row);
            ChaosChat.Global($"{(side == 2 ? "T" : "CT")} 方新国王：{king.PlayerName}");
        }
    }

    private void SyncMarkers(CCSPlayerController[] living)
    {
        if (Now < nextMarker) return;
        nextMarker = Now + .075;
        foreach (var key in outlines.Keys.ToArray())
            if (!living.Any(p => Key(p) == key && p.PlayerPawn.Raw == outlines[key].Pawn)) ClearMarkers(key);
        foreach (var p in living)
        {
            var key = Key(p);
            var pawn = p.PlayerPawn.Value!;
            if (!outlines.ContainsKey(key) &&
                pawn.CBodyComponent?.SceneNode?.GetSkeletonInstance().ModelState.ModelName is { Length: > 0 } model)
            {
                var relay = Prop(model);
                if (relay == null) continue;
                var visible = Prop(model);
                if (visible == null) { relay.Remove(); continue; }
                outlines[key] = new(p.PlayerPawn.Raw, relay, visible);
                relay.RenderMode = RenderMode_t.kRenderNone;
                visible.Render = Color.FromArgb(1, 0, 0, 0);
                Highlight(visible, p.TeamNum == 2 ? Color.Orange : Color.DeepSkyBlue);
                relay.AcceptInput("FollowEntity", pawn, relay, "!activator");
                visible.AcceptInput("FollowEntity", relay, visible, "!activator");
            }
            if (game == 41 && rulers[p.TeamNum] == key) UpdateCrown(key, pawn);
        }
    }

    private static CDynamicProp? Prop(string name)
    {
        var prop = Utilities.CreateEntityByName<CDynamicProp>("prop_dynamic");
        if (prop == null) return null;
        try
        {
            using var keys = new CEntityKeyValues();
            keys.SetString("model", name);
            keys.SetInt("solid", 0);
            keys.SetUInt("spawnflags", 256);
            prop.DispatchSpawn(keys);
            return prop;
        }
        catch
        {
            if (prop.IsValid) prop.Remove();
            throw;
        }
    }

    private static void Highlight(CDynamicProp prop, Color color)
    {
        prop.Glow.GlowRange = 0;
        prop.Glow.GlowRangeMin = 0;
        prop.Glow.GlowColorOverride = color;
        prop.Glow.GlowTeam = -1;
        prop.Glow.GlowType = 3;
    }

    private void UpdateCrown(uint key, CCSPlayerPawn pawn)
    {
        // Construct a three-prong gold marker from a model already used by the barricade.
        if (!crowns.TryGetValue(key, out var parts))
        {
            parts = new CDynamicProp[5];
            crowns[key] = parts;
            for (int i = 0; i < parts.Length; i++)
            {
                var part = Prop("models/props/de_dust/hr_dust/dust_crates/dust_crate_style_01_32x32x64.vmdl");
                if (part == null) continue;
                parts[i] = part;
                part.AcceptInput("SetScale", null, null, i == 2 ? "0.21" : i % 2 == 0 ? "0.16" : "0.1");
                part.Render = Color.Gold;
                Highlight(part, Color.Gold);
            }
        }
        var axis = Vec.Cross(Aim(pawn), Vec.UnitZ);
        axis = axis.LengthSquared() < .001f ? Vec.UnitX : Vec.Normalize(axis);
        var center = Pos(pawn) + Vec.UnitZ * (pawn.ViewOffset.Z + 25);
        for (int i = 0; i < parts.Length; i++)
            if (parts[i] is { IsValid: true } part)
                part.Teleport(Native(center + axis * ((i - 2) * 4.6f)));
    }

    private static void TransmitTo(CCheckTransmitInfo info, CDynamicProp prop, bool show)
    {
        if (!prop.IsValid) return;
        if (show) info.TransmitEntities.Add(prop);
        else
        {
            info.TransmitEntities.Remove(prop);
            if (!info.TransmitAlways.Equals(default(CFixedBitVecBase))) info.TransmitAlways.Remove(prop);
        }
    }

    internal override void Transmit(CCheckTransmitInfoList list)
    {
        if (outlines.Count == 0 && crowns.Count == 0) return;
        foreach (var (info, viewer) in list)
        {
            bool canSee = Active && Alive(viewer) && (game == 28 || rulers[viewer!.TeamNum] == Key(viewer));
            var eye = canSee ? Pos(viewer!.PlayerPawn.Value!) : Vec.Zero;
            foreach (var marker in outlines.Values)
            {
                bool show = canSee && new CHandle<CCSPlayerPawn>(marker.Pawn).Value is { IsValid: true, AbsOrigin: not null } target &&
                    target.TeamNum != viewer!.TeamNum &&
                    Vec.DistanceSquared(eye, Pos(target)) < (game == 28 ? 200 * 200 : 450 * 450);
                TransmitTo(info, marker.Relay, show);
                TransmitTo(info, marker.Outline, show);
            }
            foreach (var (key, pieces) in crowns)
                foreach (var part in pieces)
                    if (part != null) TransmitTo(info, part, Active && viewer is { IsValid: true } && Key(viewer) != key);
        }
    }

    private void Tint(CCSPlayerPawn pawn, Color? color)
    {
        uint id = pawn.EntityHandle.Raw;
        if (color is { } next)
        {
            if (colors.TryGetValue(id, out var prior) && prior.Applied == next) return;
            colors[id] = (colors.TryGetValue(id, out prior) ? prior.Old : pawn.Render, next);
            pawn.Render = next;
        }
        else
        {
            if (!colors.Remove(id, out var snapshot) || pawn.Render.ToArgb() != snapshot.Applied.ToArgb()) return;
            pawn.Render = snapshot.Old;
        }
        Utilities.SetStateChanged(pawn, "CBaseModelEntity", "m_clrRender");
    }

    private void Stroke(Vec from, Vec to, Color color, float width, double duration)
    {
        if (lines.Count >= 180 || Utilities.CreateEntityByName<CBeam>("beam") is not { IsValid: true } beam) return;
        lines.Add((new(beam.EntityHandle.Raw), Now + duration));
        beam.Render = color;
        beam.Width = width;
        beam.EndWidth = .6f;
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

    private void ExpireLines(double now)
    {
        for (int i = lines.Count - 1; i >= 0; i--)
        {
            if (lines[i].Until > now) continue;
            if (lines[i].Beam.Value is { IsValid: true } beam) beam.Remove();
            lines.RemoveAt(i);
        }
    }

    private void ClearMarkers(uint key)
    {
        if (outlines.Remove(key, out var marker))
        {
            if (marker.Outline.IsValid) marker.Outline.Remove();
            if (marker.Relay.IsValid) marker.Relay.Remove();
        }
        if (crowns.Remove(key, out var pieces))
            foreach (var piece in pieces)
                if (piece is { IsValid: true }) piece.Remove();
        if (lives.TryGetValue(key, out var life) && colors.ContainsKey(life.Pawn) &&
            new CHandle<CCSPlayerPawn>(life.Pawn).Value is { IsValid: true } pawn) Tint(pawn, null);
    }

    private void ClearAllMarkers()
    {
        foreach (var key in outlines.Keys.Concat(crowns.Keys).Distinct().ToArray()) ClearMarkers(key);
        foreach (var id in colors.Keys.ToArray())
            if (new CHandle<CCSPlayerPawn>(id).Value is { IsValid: true } pawn) Tint(pawn, null);
        colors.Clear();
        ExpireLines(double.PositiveInfinity);
    }
}
