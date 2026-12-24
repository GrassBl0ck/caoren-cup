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
        public bool InsideSmoke;
        public double NextSmoke, FireProtection, NextFire, LastBurn = -1;
    }

    private sealed class Cloud(uint raw, uint owner, Vec point, double end)
    {
        public readonly CHandle<CSmokeGrenadeProjectile> Handle = new(raw);
        public readonly CHandle<CCSPlayerController> Owner = new(owner);
        public readonly Vec Point = point;
        public readonly double End = end;
        public bool Ending;
        public bool Warn;
    }

    private sealed class Flame(uint raw)
    {
        public readonly CHandle<CInferno> Handle = new(raw);
        public System.Drawing.Color? Original;
    }

    private readonly List<Cloud> _clouds = [];
    private readonly List<Flame> _fires = [];
    private double _elementsAt;

    internal override void Created(CEntityInstance entity)
    {
        if (_closed || !_started || !entity.IsValid) return;
        if (entity.DesignerName == "inferno" && (Has("G05") || Has("G12")))
            _fires.Add(new(entity.EntityHandle.Raw));
        if (entity.DesignerName == "smokegrenade_projectile" && (Has("G04") || Has("G10")))
        {
            var handle = new CHandle<CSmokeGrenadeProjectile>(entity.EntityHandle.Raw);
            Server.NextFrame(() =>
            {
                if (_closed || handle.Value is not { IsValid: true } smoke) return;
                smoke.SmokeColor.X = Has("G04") ? 150 : 30;
                smoke.SmokeColor.Y = Has("G04") ? 40 : 220;
                smoke.SmokeColor.Z = Has("G04") ? 220 : 180;
                Utilities.SetStateChanged(smoke, "CSmokeGrenadeProjectile", "m_vSmokeColor");
            });
        }
    }

    private void Smoke(EventSmokegrenadeDetonate ev)
    {
        var point = new Vec(ev.X, ev.Y, ev.Z);
        var source = ev.Entityid > 0 ? Utilities.GetEntityFromIndex<CSmokeGrenadeProjectile>(ev.Entityid) : null;
        if (source == null && ev.Userid is { IsValid: true } owner)
        {
            var near = Utilities.FindAllEntitiesByDesignerName<CSmokeGrenadeProjectile>("smokegrenade_projectile")
                .Where(s => s.IsValid && s.Thrower.Raw == owner.PlayerPawn.Raw && s.AbsOrigin is { } at &&
                    Vec.DistanceSquared(VectorOf(at), point) < 2500).Take(2).ToArray();
            if (near.Length == 1) source = near[0];
        }
        if (source is not { IsValid: true, DesignerName: "smokegrenade_projectile" } ||
            _clouds.Any(cloud => cloud.Handle.Raw == source.EntityHandle.Raw)) return;
        int duration = Has("G09") ? 2 : Has("G10") ? 4 : 10;
        _clouds.Add(new(source.EntityHandle.Raw, ev.Userid?.EntityHandle.Raw ?? uint.MaxValue, point, Now + duration));
    }

    private void EnterFire(Life life)
    {
        if (life.InFire) return;
        life.InFire = true;
        if (life.FireReady > Now) return;
        life.FireReady = Now + 8;
        life.FireProtection = Now + 1;
        life.Acceleration = Now + 2;
    }

    private static bool InArea(CInferno fire, Vec position)
    {
        var active = fire.FireIsBurning;
        var points = fire.FirePositions;
        for (int i = 0; i < Math.Min(fire.FireCount, Math.Min(active.Length, points.Length)); i++)
            if (active[i] && Vec.DistanceSquared(position, VectorOf(points[i])) < 60 * 60) return true;
        return false;
    }

    private void Elements(CCSPlayerController[] players)
    {
        if (_elementsAt > Now || !(Has("G04") || Has("G05") || Has("G09") || Has("G10") || Has("G12"))) return;
        _elementsAt = Now + .05;
        for (int i = _fires.Count - 1; i >= 0; i--)
        {
            var flame = _fires[i];
            if (flame.Handle.Value is not { IsValid: true } fire)
            {
                _fires.RemoveAt(i);
                continue;
            }
            if (Has("G05") && flame.Original == null)
            {
                flame.Original = fire.Render;
                fire.Render = System.Drawing.Color.LimeGreen;
                Utilities.SetStateChanged(fire, "CBaseModelEntity", "m_clrRender");
            }
        }
        foreach (var cloud in _clouds)
        {
            cloud.Warn = Has("G10") && !cloud.Ending && Now >= cloud.End - 1;
            cloud.Ending |= cloud.Warn;
        }
        foreach (var player in players)
        {
            if (!Alive(player)) continue;
            var pawn = player.PlayerPawn.Value!;
            var life = State(player);
            var position = At(pawn);
            bool fireHere = life.LastBurn + .3 > Now;
            foreach (var flame in _fires)
                if (flame.Handle.Value is { IsValid: true, InPostEffectTime: false } fire && InArea(fire, position))
                {
                    fireHere = true;
                    break;
                }
            if (fireHere)
            {
                if (Has("G12")) EnterFire(life);
                if (Has("G05") && life.NextFire <= Now)
                {
                    Heal(pawn, 8);
                    life.NextFire = Now + .5;
                }
            }
            else life.InFire = false;
            if (Has("G09")) continue;
            Cloud? active = null;
            foreach (var cloud in _clouds)
            {
                if (Now >= cloud.End || Vec.DistanceSquared(position, cloud.Point) > 144 * 144 ||
                    cloud.Handle.Value is not { IsValid: true, DidSmokeEffect: true }) continue;
                if (cloud.Warn) ChaosChat.Reply(player, "治疗烟雾将在 1 秒后消散。");
                active ??= cloud;
            }
            if (active == null) { life.InsideSmoke = false; continue; }
            if (!life.InsideSmoke)
                ChaosChat.Reply(player, Has("G04") ? "正在受到毒烟伤害。" : "烟雾急诊室正在治疗你。");
            life.InsideSmoke = true;
            if (life.NextSmoke > Now) continue;
            life.NextSmoke = Now + .5;
            if (Has("G10"))
            {
                int before = pawn.Health;
                Heal(pawn, 10);
                if (active.Owner.Value is { IsValid: true } medic)
                    context.Evidence.Heal(medic, player, pawn.Health - before);
            }
            else
            {
                context.Hit(active.Owner.Value is { IsValid: true } source ? source : player, pawn, 6);
                if (_closed || !context.Playing) return;
            }
        }
        for (int i = _clouds.Count - 1; i >= 0; i--)
        {
            var cloud = _clouds[i];
            if (Now < cloud.End && cloud.Handle.Value is { IsValid: true }) continue;
            _clouds.RemoveAt(i);
            if (cloud.Handle.Value is { IsValid: true } smoke) smoke.Remove();
        }
    }

    private void ClearElements()
    {
        foreach (var cloud in _clouds)
            if (cloud.Handle.Value is { IsValid: true } smoke) smoke.Remove();
        foreach (var flame in _fires)
            if (flame.Handle.Value is { IsValid: true } fire && flame.Original is { } color &&
                fire.Render.ToArgb() == System.Drawing.Color.LimeGreen.ToArgb())
            {
                fire.Render = color;
                Utilities.SetStateChanged(fire, "CBaseModelEntity", "m_clrRender");
            }
        _clouds.Clear();
        _fires.Clear();
    }
}
