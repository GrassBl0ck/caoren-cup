using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using System.Drawing;
using Vec = System.Numerics.Vector3;

namespace CaorenCup.Gamemodes.Chaos;

internal sealed class VolleyState(double end, float initialSpeed, float originalDamage)
{
    public double End => end;
    public int Level { get; private set; }
    public bool Extreme { get; private set; }
    public bool Sounded;
    public int Bounces;
    public uint LastStriker;
    public string Original = "";
    public bool LastExtreme;
    public float Damage => originalDamage * (1 + .3f * Level);
    public float Speed => initialSpeed * (Extreme ? 3 : 1 + .25f * Level);

    public bool Strike(double now, int bounces)
    {
        if (now >= End) return false;
        Bounces = bounces;
        Extreme |= End - now <= .5;
        Level = Extreme ? 5 : Math.Min(5, Level + 1);
        return true;
    }
}

internal sealed partial class ArenaRound
{
    private sealed class Path(uint owner, int team, Vec start)
    {
        public readonly uint Owner = owner;
        public readonly int Team = team;
        public Vec Last = start;
        public double TrailAt;
    }

    private readonly Dictionary<uint, Path> flying = [];
    private readonly Dictionary<uint, VolleyState> volleys = [];
    private readonly HashSet<uint> bankKills = [], extremeKills = [];
    private bool spawning;
    private static readonly Color[] BallColors = [Color.White, Color.White, Color.DodgerBlue,
        Color.MediumPurple, Color.Red, Color.Gold];

    internal override void Created(CEntityInstance entity)
    {
        if (disposed || spawning || !Active ||
            !(game == 23 && entity.DesignerName == "decoy_projectile" ||
              game == 36 && entity.DesignerName == "hegrenade_projectile")) return;
        var raw = entity.EntityHandle.Raw;
        double when = Now;
        Server.NextFrame(() =>
        {
            if (disposed || !Active || new CHandle<CBaseCSGrenadeProjectile>(raw).Value is not
                { IsValid: true, AbsOrigin: { } pos } grenade ||
                grenade.Thrower.Value?.Controller.Value?.As<CCSPlayerController>() is not { IsValid: true } owner ||
                !lives.TryGetValue(Key(owner), out var life)) return;
            var start = VecOf(pos);
            flying[raw] = new(Key(owner), owner.TeamNum, start);
            if (game == 36)
            {
                grenade.DetonateTime = Server.CurrentTime + (float)(when + 5 - Now);
                var scale = grenade.GravityScale > 0 ? grenade.GravityScale : 1;
                grenade.GravityScale = grenade.ActualGravityScale = scale * .5f;
                volleys[raw] = new(when + 5, Math.Max(1, grenade.AbsVelocity.Length()), grenade.Damage)
                    { Original = context.Evidence.Row(owner)?.Id ?? "" };
                return;
            }
            life.ShieldUntil = 0;
            if (++life.Throws % 6 != 0) return;
            foreach (float yaw in new[] { -.34f, -.17f, .17f, .34f })
            {
                var velocity = Vec.Transform(VecOf(grenade.AbsVelocity),
                    System.Numerics.Quaternion.CreateFromAxisAngle(Vec.UnitZ, yaw));
                CreateDecoy(owner, start, velocity);
            }
        });
    }

    private void CreateDecoy(CCSPlayerController owner, Vec start, Vec velocity)
    {
        spawning = true;
        CDecoyProjectile? copy = null;
        try
        {
            copy = Utilities.CreateEntityByName<CDecoyProjectile>("decoy_projectile");
            if (copy == null) return;
            copy.Thrower.Raw = copy.OriginalThrower.Raw = copy.OwnerEntity.Raw = owner.PlayerPawn.Raw;
            copy.TeamNum = owner.TeamNum;
            copy.ItemIndex = 47;
            copy.DispatchSpawn();
            copy.Teleport(Native(start), new QAngle(), Native(velocity));
            flying[copy.EntityHandle.Raw] = new(Key(owner), owner.TeamNum, start);
        }
        catch
        {
            if (copy is { IsValid: true }) copy.Remove();
            throw;
        }
        finally { spawning = false; }
    }

    private void ProjectileTick(CCSPlayerController[] living)
    {
        foreach (var (raw, path) in flying.ToArray())
        {
            var projectile = new CHandle<CBaseCSGrenadeProjectile>(raw).Value;
            if (projectile is not { IsValid: true, AbsOrigin: { } origin })
            {
                flying.Remove(raw);
                volleys.Remove(raw);
                continue;
            }
            var point = VecOf(origin);
            Color tint;
            float width = 1.6f;
            if (volleys.TryGetValue(raw, out var ball))
            {
                if (!ball.Sounded && Now >= ball.End - 1)
                {
                    ball.Sounded = true;
                    projectile.EmitSound("C4.Beep");
                }
                tint = BallColors[ball.Level];
                width += ball.Level * .55f;
                if (ball.Extreme && projectile.Bounces > ball.Bounces)
                    projectile.DetonateTime = Server.CurrentTime;
            }
            else
            {
                tint = path.Team == 2 ? Color.Orange : Color.DeepSkyBlue;
                if (HitWithDecoy(raw, path, point, projectile, living)) continue;
            }
            if (Now >= path.TrailAt && Vec.DistanceSquared(path.Last, point) > 4)
            {
                Stroke(path.Last, point, tint, width, .18);
                path.TrailAt = Now + .045;
            }
            path.Last = point;
        }
    }

    private bool HitWithDecoy(uint raw, Path path, Vec point, CBaseCSGrenadeProjectile projectile,
        CCSPlayerController[] living)
    {
        if (projectile.AbsVelocity.Length() < 20 ||
            new CHandle<CCSPlayerController>(path.Owner).Value is not { IsValid: true } owner ||
            owner.TeamNum != path.Team) return false;
        foreach (var p in living)
        {
            if (!Alive(p) || p.TeamNum == path.Team || !lives.TryGetValue(Key(p), out var life) ||
                life.ShieldUntil > Now) continue;
            var pawn = p.PlayerPawn.Value!;
            var at = Pos(pawn);
            if (Vec.DistanceSquared(at, point) > 110 * 110 ||
                !CrossesHull(path.Last - at, point - at, VecOf(pawn.Collision.Mins), VecOf(pawn.Collision.Maxs)) ||
                !Clear(point, at + Vec.UnitZ * 32, projectile, p.PlayerPawn.Raw)) continue;
            if (projectile.Bounces > 0) bankKills.Add(Key(p));
            context.Hit(owner, pawn, 1);
            if (Alive(p)) bankKills.Remove(Key(p));
            flying.Remove(raw);
            if (projectile.IsValid) projectile.Remove();
            return true;
        }
        return false;
    }

    internal static bool CrossesHull(Vec from, Vec to, Vec min, Vec max)
    {
        float entry = 0, exit = 1;
        for (int axis = 0; axis < 3; axis++)
        {
            float delta = to[axis] - from[axis];
            float low = min[axis] - 3, high = max[axis] + 3;
            if (Math.Abs(delta) < .001f)
            {
                if (from[axis] < low || from[axis] > high) return false;
                continue;
            }
            float a = (low - from[axis]) / delta, b = (high - from[axis]) / delta;
            entry = Math.Max(entry, Math.Min(a, b));
            exit = Math.Min(exit, Math.Max(a, b));
            if (entry > exit) return false;
        }
        return true;
    }

    private void Volley(CCSPlayerController p, Life life)
    {
        if (Now < life.LastSwing) return;
        life.LastSwing = Now + .25;
        var pawn = p.PlayerPawn.Value!;
        var eye = Pos(pawn) + Vec.UnitZ * pawn.ViewOffset.Z;
        var aim = Aim(pawn);
        foreach (var (raw, ball) in volleys)
        {
            if (new CHandle<CHEGrenadeProjectile>(raw).Value is not { IsValid: true, AbsOrigin: { } at } he) continue;
            var delta = VecOf(at) - eye;
            if (delta.LengthSquared() > 150 * 150 || Vec.Dot(delta, aim) <= 0 ||
                !Clear(eye, VecOf(at), pawn, raw) || !ball.Strike(Now, he.Bounces)) continue;
            ball.LastStriker = Key(p);
            ball.LastExtreme = ball.End - Now <= .5;
            if (context.Evidence.Row(p) is { } line)
            {
                line.Add("slaps");
                if (ball.LastExtreme) line.Add("extreme");
                line["maxLevel"] = Math.Max(line["maxLevel"], ball.Level);
            }
            he.Thrower.Raw = he.OriginalThrower.Raw = he.OwnerEntity.Raw = p.PlayerPawn.Raw;
            he.TeamNum = p.TeamNum;
            he.Damage = ball.Damage;
            he.Teleport(null, null, Native(aim * ball.Speed));
        }
    }

    private void ClearProjectiles()
    {
        foreach (var raw in flying.Keys)
            if (new CHandle<CBaseCSGrenadeProjectile>(raw).Value is { IsValid: true } projectile)
                projectile.Remove();
        flying.Clear();
        volleys.Clear();
        bankKills.Clear();
        extremeKills.Clear();
    }
}
