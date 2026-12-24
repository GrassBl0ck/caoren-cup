using System.Drawing;
using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Vec = System.Numerics.Vector3;
using static CaorenCup.Gamemodes.Chaos.BladeScene;

namespace CaorenCup.Gamemodes.Chaos;

internal sealed partial class MovementRound
{
    private sealed record Marker(CHandle<CDynamicProp> Handle, uint Pawn, byte Team, Vec Position);
    private readonly Dictionary<uint, Marker> _markers = [];
    private bool _hunting;
    private double _echoEnd;
    private int _warningCycle;
    private double _nextLava;
    private readonly HashSet<(int X, int Y, int Z)> _markedFloor = [];

    internal static bool Hunting(double time) => time % 12 >= 6;
    internal static bool Erupting(double time) => time >= 12 && time % 12 < 6;
    internal static bool SafePlatform(bool box, float normalZ, float drop) =>
        box || normalZ >= .98f && drop >= 48;

    internal override bool MuteMovement(CCSPlayerController player, bool landing) =>
        game == 31 && _hunting || game == 30 && _lives.GetValueOrDefault(player.PlayerPawn.Raw)?.Shape == 0;

    private void Hunt(CCSPlayerController[] players, double now)
    {
        bool changed = _hunting != Hunting(now);
        if (changed)
        {
            _hunting = !_hunting;
            ClearMarkers();
            _echoEnd = now + 2;
            ChaosChat.Global(_hunting ? "猎杀开始 · 敌人完全隐身，残影只保留两秒。" : "侦察开始 · 1200 单位内可见敌人。");
        }
        if (!_hunting)
        {
            foreach (var raw in _markers.Keys.ToArray())
                if (!players.Any(p => p.PlayerPawn.Raw == raw)) RemoveMarker(raw);
        }
        else if (now >= _echoEnd && _markers.Count > 0) ClearMarkers();

        foreach (var p in players)
        {
            var pawn = p.PlayerPawn.Value!;
            State(pawn);
            if (_hunting)
            {
                var radar = pawn.EntitySpottedState;
                if (radar.Spotted || radar.SpottedByMask.ContainsAnyExcept(0u))
                {
                    radar.Spotted = false;
                    radar.SpottedByMask.Clear();
                    Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_entitySpottedState");
                }
                if (!changed) continue;
            }
            if (!_markers.ContainsKey(pawn.EntityHandle.Raw)) CreateMarker(p, pawn);
        }
    }

    private void CreateMarker(CCSPlayerController actor, CCSPlayerPawn pawn)
    {
        if (pawn.AbsOrigin is not { } feet || pawn.CBodyComponent?.SceneNode?.GetSkeletonInstance().ModelState.ModelName
            is not { Length: > 0 } model ||
            Utilities.CreateEntityByName<CDynamicProp>("prop_dynamic") is not { IsValid: true } prop) return;
        _markers[pawn.EntityHandle.Raw] = new(new(prop.EntityHandle.Raw), pawn.EntityHandle.Raw, actor.TeamNum, Point(feet));
        using var keys = new CEntityKeyValues();
        keys.SetString("model", model);
        keys.SetInt("solid", 0);
        keys.SetUInt("spawnflags", 256);
        prop.DispatchSpawn(keys);
        prop.Teleport(feet, new QAngle(0, pawn.EyeAngles.Y, 0), null);
        prop.RenderMode = RenderMode_t.kRenderTransAlpha;
        prop.Render = Color.FromArgb(1, 255, 255, 255);
        prop.Glow.GlowColorOverride = _hunting ? Color.LightSteelBlue : Color.OrangeRed;
        prop.Glow.GlowRange = 0;
        prop.Glow.GlowTeam = -1;
        prop.Glow.GlowType = 3;
        if (!_hunting) prop.AcceptInput("FollowEntity", pawn, prop, "!activator");
    }

    private static void Hide(CCheckTransmitInfo info, CEntityInstance entity)
    {
        info.TransmitEntities.Remove(entity.Index);
        if (!info.TransmitAlways.Equals(default(CFixedBitVecBase))) info.TransmitAlways.Remove(entity.Index);
    }

    internal override void Transmit(CCheckTransmitInfoList list)
    {
        if (game != 31 || !context.Playing) return;
        var live = Utilities.GetPlayers().Where(Alive).ToArray();
        foreach (var (info, viewer) in list)
        {
            if (viewer is not { IsValid: true }) continue;
            foreach (var marker in _markers.Values)
            {
                if (marker.Handle.Value is not { IsValid: true } prop) continue;
                var at = _hunting ? marker.Position :
                    new CHandle<CCSPlayerPawn>(marker.Pawn).Value?.AbsOrigin is { } origin ? Point(origin) : default;
                if (viewer.TeamNum is 2 or 3 && marker.Team != viewer.TeamNum && viewer.PawnIsAlive &&
                    viewer.PlayerPawn.Value?.AbsOrigin is { } eye && (_hunting || Vec.DistanceSquared(Point(eye), at) <= 1200 * 1200))
                    info.TransmitEntities.Add(prop);
                else Hide(info, prop);
            }
            if (!_hunting) continue;
            foreach (var actor in live)
            {
                if (!CarnivalRules.HideFrom(true, actor.TeamNum, viewer.TeamNum) || actor.PlayerPawn.Value is not { } pawn) continue;
                Hide(info, pawn);
                if (pawn.WeaponServices is { } weapons)
                    foreach (var weapon in weapons.MyWeapons)
                        if (weapon.Value is { IsValid: true } carried && carried.OwnerEntity.Raw == pawn.EntityHandle.Raw)
                            Hide(info, carried);
                foreach (var wearable in pawn.MyWearables)
                    if (wearable.Value is { IsValid: true } item) Hide(info, item);
                for (var child = pawn.CBodyComponent?.SceneNode?.Child; child != null; child = child.NextSibling)
                {
                    if (child.Owner is { IsValid: true } part) Hide(info, part);
                    for (var attachment = child.Child; attachment != null; attachment = attachment.NextSibling)
                        if (attachment.Owner is { IsValid: true } model) Hide(info, model);
                }
            }
        }
    }

    private void RemoveMarker(uint raw)
    {
        if (_markers.Remove(raw, out var marker) && marker.Handle.Value is { IsValid: true } entity)
            entity.Remove();
    }

    private void ClearMarkers()
    {
        foreach (var raw in _markers.Keys.ToArray()) RemoveMarker(raw);
    }

    private static string LavaHint(double now)
    {
        double since = now % 12;
        if (Erupting(now)) return $"岩浆 · 离地或进烟 · {Math.Ceiling(6 - since)} 秒";
        return $"岩浆将在 {Math.Ceiling(12 - since)} 秒后爆发";
    }

    private static bool CoolGround(CCSPlayerPawn pawn, Vec feet, out Vec ground)
    {
        ground = feet;
        var surface = new TraceOptions { InteractsWith = Masks.PlayerSolid, InteractsExclude = Contents.Player | Contents.Npc };
        var floor = Trace.TraceEndShape(Native(feet + Vec.UnitZ * 4), Native(feet - Vec.UnitZ * 256), pawn, surface);
        if (floor.IsAllSolid || floor.Fraction >= 1) return true;
        ground = Point(floor.EndPos);
        if (CaorenCupSmokeCoverage.Contains(Native(ground + Vec.UnitZ * 3))) return true;
        bool box = floor.HitEntity() is { IsValid: true } prop && prop.DesignerName.StartsWith("prop_", StringComparison.Ordinal) &&
            prop.As<CBaseModelEntity>().CBodyComponent?.SceneNode?.GetSkeletonInstance().ModelState.ModelName is { } name &&
            (name.Contains("crate", StringComparison.OrdinalIgnoreCase) || name.Contains("box", StringComparison.OrdinalIgnoreCase));
        if (box || floor.Normal.Z < .98f) return SafePlatform(box, floor.Normal.Z, 0);

        // Require a ledge, not merely a point far down a ramp or staircase.
        for (int i = 0; i < 8; i++)
        {
            var angle = i * MathF.Tau / 8;
            var step = new Vec(MathF.Cos(angle), MathF.Sin(angle), 0) * 32;
            for (int j = 1; j <= 4; j++)
            {
                var at = ground + step * j;
                var ray = Trace.TraceEndShape(Native(at + Vec.UnitZ * 6), Native(at - Vec.UnitZ * 550), pawn, surface);
                if (ray.IsAllSolid || ray.Fraction >= 1 || ray.Normal.Z < .7f) break;
                var drop = floor.EndPos.Z - ray.EndPos.Z;
                if (SafePlatform(false, floor.Normal.Z, drop)) return true;
                if (Math.Abs(drop) > 6) break;
            }
        }
        return false;
    }

    private void Lava(CCSPlayerController[] players, double now)
    {
        int next = (int)(now / 12) + 1;
        if (now % 12 >= 9 && _warningCycle != next)
        {
            _warningCycle = next;
            ChaosChat.Global("岩浆将在 3 秒后爆发，跳跃、上箱或进烟躲避。");
            foreach (var player in players) player.EmitSound("C4.Beep");
        }
        if (!Erupting(now) || now < _nextLava) return;
        _nextLava = (Math.Floor(now * 4) + 1) / 4;
        _markedFloor.Clear();
        foreach (var player in players)
        {
            if (!context.Playing || player.PlayerPawn.Value is not { IsValid: true, AbsOrigin: { } point } pawn) continue;
            // The landing zone stays visible during a jump. Damage still requires ground contact.
            if (CoolGround(pawn, Point(point), out var ground)) continue;
            if (_markedFloor.Add(((int)ground.X / 36, (int)ground.Y / 36, (int)ground.Z / 16)))
            {
                var center = ground + Vec.UnitZ * 2;
                for (int i = -1; i <= 1; i++)
                {
                    var edge = center + Vec.UnitY * i * 12;
                    context.Projectiles.Stroke(edge - Vec.UnitX * 20, edge + Vec.UnitX * 20, Color.OrangeRed, 5, .24);
                }
            }
            if ((pawn.Flags & (uint)PlayerFlags.FL_ONGROUND) != 0) context.Hit(player, pawn, 5, origin: new("lava"));
        }
    }
}
