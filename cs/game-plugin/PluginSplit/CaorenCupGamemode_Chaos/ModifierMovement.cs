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
        public bool Jump, Air, Braked, SafeLanding, InFire;
        public double Grounded = -1, Crouch = -1, Bounce, Immune, Sprint, ChargeReady, PopReady, ImpulseReady;
        public double Hover, Silent, SilenceReady, FireReady, Acceleration, NextScale;
        public float High, HoverZ, OriginalScale, OriginalSpeed, AppliedSpeed, AppliedScale;
        public float? WrittenGravity;
        public float Gravity, ActualGravity;
        public int Jumps, Pops;
    }

    private static bool Ground(CCSPlayerPawn pawn) => (pawn.Flags & (uint)PlayerFlags.FL_ONGROUND) != 0;

    internal override bool MuteMovement(CCSPlayerController player, bool landing) =>
        Has("M07") && _started && !_closed &&
        (landing || _lives.TryGetValue(player.EntityHandle.Raw, out var life) && Now < life.Silent);

    private void Move(CCSPlayerController p, CCSPlayerPawn pawn, Life life)
    {
        double now = Now;
        if (Has("M21") || Has("M24"))
        {
            if (life.WrittenGravity == null)
            {
                life.Gravity = pawn.GravityScale;
                life.ActualGravity = pawn.ActualGravityScale;
            }
            float world = _worldGravity;
            if (world > 0)
            {
                float scale = (Has("M21") ? 200 : ModifierRules.Gravity(now)) / world;
                pawn.GravityScale = pawn.ActualGravityScale = scale;
                life.WrittenGravity = scale;
            }
        }
        if (now >= life.NextScale && BodyScaleAt(now) is { } desiredScale)
        {
            life.NextScale = now + .1;
            SetSize(pawn, life, desiredScale);
        }
        if (life.Sprint > now || life.Acceleration > now)
        {
            if (life.AppliedSpeed <= 0)
                life.OriginalSpeed = pawn.VelocityModifier;
            life.AppliedSpeed = life.OriginalSpeed * (life.Sprint > now ? 1.6f : 1.4f);
            if (pawn.VelocityModifier != life.AppliedSpeed)
                CaorenCupPlayerMovement.SetMultiplier(pawn, life.AppliedSpeed);
        }
        else RestoreSpeed(pawn, life);

        if (!_trackJump) return;
        bool jump = (p.Buttons & PlayerButtons.Jump) != 0;
        bool pressed = jump && !life.Jump;
        life.Jump = jump;
        if (pawn.MoveType != MoveType_t.MOVETYPE_WALK) return;
        var pos = At(pawn);
        if (Ground(pawn))
        {
            if (life.Grounded < 0) life.Grounded = now;
            if (now - life.Grounded >= .2) life.Pops = 0;
            if (life.Air && Has("M07") && now >= life.SilenceReady && life.High - pos.Z >= 96)
            {
                life.Silent = now + 2;
                life.SilenceReady = now + 5;
            }
            life.High = pos.Z;
            life.Air = life.Braked = false;
            if (life.Hover > 0 && context.Evidence.Row(p) is { } grounded) context.Evidence.Hover(grounded, 0);
            life.Hover = 0;
            life.Jumps = 0;
            if (now - life.Grounded >= .1) life.SafeLanding = false;
            if ((p.Buttons & PlayerButtons.Duck) == 0) life.Crouch = -1;
            else if (life.Crouch < 0) life.Crouch = now;
            return;
        }

        life.High = life.Air ? Math.Max(life.High, pos.Z) : pos.Z;
        life.Grounded = life.Crouch = -1;
        bool extra = pressed && life.Air;
        life.Air = true;
        var v = VectorOf(pawn.AbsVelocity);
        if (extra && Has("M16") && ModifierRules.TryAirJump(ref life.Jumps, v.Z))
            pawn.Teleport(null, null, Native(v with { Z = 200 }));
        if (extra && Has("M15") && !life.Braked)
        {
            life.Braked = life.SafeLanding = true;
            pawn.Teleport(null, null, Native(v with { Z = Math.Min(-700, v.Z) }));
        }
        if (Has("M14"))
        {
            if (life.Hover > 0)
            {
                bool stop = pressed || now >= life.Hover;
                if (stop)
                {
                    life.Hover = 0;
                    if (context.Evidence.Row(p) is { } released) context.Evidence.Hover(released, 0);
                }
                pawn.Teleport(stop ? null : Native(pos with { Z = life.HoverZ }), null, Native(v with { Z = 0 }));
            }
            else if (extra && !life.Braked && v.Z < 0)
            {
                life.Hover = now + 1.2;
                if (context.Evidence.Row(p) is { } hovering) context.Evidence.Hover(hovering, life.Hover);
                life.HoverZ = pos.Z;
                life.Braked = true;
                pawn.Teleport(null, null, Native(v with { Z = 0 }));
            }
        }
        if (Has("M19") && now >= life.Bounce) Reflect(pawn, life, pos, VectorOf(pawn.AbsVelocity));
    }

    private void Spring(CCSPlayerController p, Life life)
    {
        if (!Has("M04") || (p.Buttons & PlayerButtons.Duck) == 0 ||
            !ModifierRules.Charge(life.Crouch, Now, life.ChargeReady)) return;
        var pawn = p.PlayerPawn.Value!;
        life.SafeLanding = true;
        life.ChargeReady = Now + 4;
        life.Crouch = -1;
        pawn.Teleport(null, null, Native(VectorOf(pawn.AbsVelocity) with { Z = 480 }));
    }

    private void Reflect(CCSPlayerPawn pawn, Life life, Vec at, Vec velocity)
    {
        var horizontal = velocity with { Z = 0 };
        float speed = horizontal.Length();
        if (speed < 35) return;
        var start = at + Vec.UnitZ * .5f;
        var trace = Trace.TraceHullShape(Native(start), Native(start + horizontal * (Server.TickInterval * 1.5f)),
            pawn.Collision.Mins, pawn.Collision.Maxs, pawn,
            new TraceOptions { InteractsWith = Contents.Solid | Contents.PlayerClip | Contents.Window | Contents.WorldGeometry });
        if (!trace.DidHit() || trace.IsAllSolid || Math.Abs(trace.Normal.Z) > .35f) return;
        var normal = Vec.Normalize(VectorOf(trace.Normal) with { Z = 0 });
        if (Vec.Dot(normal, horizontal) >= 0) return;
        var reflected = Vec.Reflect(horizontal, normal) * (ModifierRules.BounceSpeed(speed) / speed);
        pawn.Teleport(null, null, Native(reflected with { Z = velocity.Z }));
        life.Bounce = Now + .15;
    }

    private void Impulse(CCSPlayerPawn target, CCSPlayerPawn source, Life life, int loss)
    {
        if (Has("M18"))
        {
            var v = VectorOf(target.AbsVelocity);
            if (ModifierRules.TryPop(ref life.Pops, ref life.PopReady, v.Z, Now, out float lift))
            {
                life.Grounded = -1;
                target.Teleport(null, null, Native(v with { Z = lift }));
                context.Evidence.Add(target.Controller.Value?.As<CCSPlayerController>(), "controlled");
            }
        }
        else if ((Has("M09") || Has("M17")) && life.ImpulseReady <= Now)
        {
            bool pull = Has("M17");
            if (CaorenCupPlayerMovement.Knockback(target, source, ModifierRules.Impulse(loss, pull), pull ? 20 : 100))
            {
                life.ImpulseReady = Now + (pull ? .35 : .25);
                context.Evidence.Add(target.Controller.Value?.As<CCSPlayerController>(), "controlled");
            }
        }
    }

    private void SetSize(CCSPlayerPawn pawn, Life life, float desired)
    {
        if (pawn.CBodyComponent?.SceneNode is not { } node) return;
        float current = node.GetSkeletonInstance().Scale;
        if (current <= 0 || Math.Abs(current - desired) < .004f) return;
        if (life.AppliedScale <= 0) life.OriginalScale = current;
        if (desired > current)
        {
            var at = At(pawn) + Vec.UnitZ;
            var trace = Trace.TraceHullShape(Native(at), Native(at + Vec.UnitZ),
                new(-16 * desired, -16 * desired, 0), new(16 * desired, 16 * desired, 72 * desired), pawn);
            if (trace.IsAllSolid || trace.Fraction < .99f) return;
        }
        if (CaorenCupBodyScale.TryApplyTemporary(pawn, this, desired)) life.AppliedScale = desired;
    }

    private static void RestoreSpeed(CCSPlayerPawn pawn, Life life)
    {
        if (life.AppliedSpeed <= 0) return;
        if (pawn.VelocityModifier == life.AppliedSpeed)
            CaorenCupPlayerMovement.SetMultiplier(pawn, life.OriginalSpeed);
        life.AppliedSpeed = 0;
    }

    internal float? BodyScaleAt(double now)
    {
        if (Has("M12")) return .7f;
        return Has("M11") && !context.IsManual("bodycycle") ? ModifierRules.Body(now) : null;
    }

    internal void ReleaseBodyCycle()
    {
        if (!Has("M11")) return;
        foreach (var life in _lives.Values) RestoreScale(life);
    }

    private void RestoreScale(Life life)
    {
        if (life.AppliedScale <= 0) return;
        CaorenCupBodyScale.ReleaseTemporary(life.Pawn.Raw, this, life.OriginalScale, life.AppliedScale);
        life.AppliedScale = 0;
    }

    private void RestoreMovement(Life life)
    {
        RestoreScale(life);
        if (life.Pawn.Value is not { IsValid: true } pawn) return;
        RestoreSpeed(pawn, life);
        if (life.WrittenGravity is not { } scale) return;
        if (pawn.GravityScale == scale) pawn.GravityScale = life.Gravity;
        if (pawn.ActualGravityScale == scale) pawn.ActualGravityScale = life.ActualGravity;
    }
}
