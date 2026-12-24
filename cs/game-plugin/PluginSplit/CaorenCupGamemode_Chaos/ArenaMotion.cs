using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Vec = System.Numerics.Vector3;

namespace CaorenCup.Gamemodes.Chaos;

internal static class ArenaPhysics
{
    public static int Gravity(int roll) => roll switch
    {
        < 15 => 800, < 40 => 200, < 55 => 1600, < 75 => 0, _ => -400
    };

    public static int CrashDamage(float speed) => Math.Clamp((int)MathF.Round(speed / 40), 10, 20);
    public static float Recoil(string weapon) => weapon switch
    {
        "awp" or "nova" or "sawedoff" or "mag7" => 385,
        "deagle" or "ssg08" or "revolver" or "xm1014" => 265,
        "ak47" or "m4a1" or "m4a1_silencer" or "aug" or "sg556" => 118,
        "negev" or "m249" or "mac10" or "p90" or "mp9" => 78,
        _ => 99
    };

    public static Vec Limit(Vec speed, float cap) =>
        speed.LengthSquared() > cap * cap ? Vec.Normalize(speed) * cap : speed;

    public static int Lift(int pushes, float speed, bool ready)
    {
        int target = pushes == 0 ? 230 : 160;
        return ready && pushes < 2 && speed < target ? target : 0;
    }
}

internal sealed partial class ArenaRound
{
    private sealed class GravityState(CCSPlayerPawn pawn)
    {
        public readonly float Scale = pawn.GravityScale, Actual = pawn.ActualGravityScale;
        public readonly bool Disabled = pawn.GravityDisabled, ActualDisabled = pawn.GravityActuallyDisabled;
        public float Applied;
    }

    // Negative and zero server cvars are not portable. Use a normal world
    // gravity and scope the five states to participant pawns, restoring on exit.
    private void ApplyGravity(CCSPlayerPawn pawn, Life life)
    {
        life.Gravity ??= new(pawn);
        float scale = gravity / 800f;
        life.Gravity.Applied = scale;
        pawn.GravityScale = pawn.ActualGravityScale = scale;
        pawn.GravityDisabled = pawn.GravityActuallyDisabled = gravity == 0;
    }

    private static void RestoreGravity(Life life)
    {
        if (life.Gravity is not { } previous) return;
        life.Gravity = null;
        if (new CHandle<CCSPlayerPawn>(life.Pawn).Value is not { IsValid: true } pawn) return;
        if (pawn.GravityScale == previous.Applied) pawn.GravityScale = previous.Scale;
        if (pawn.ActualGravityScale == previous.Applied) pawn.ActualGravityScale = previous.Actual;
        if (pawn.GravityDisabled == (previous.Applied == 0)) pawn.GravityDisabled = previous.Disabled;
        if (pawn.GravityActuallyDisabled == (previous.Applied == 0)) pawn.GravityActuallyDisabled = previous.ActualDisabled;
    }

    private double gravityAt;
    private int gravity = 800, nextGravity;
    private bool warned;

    private void ScheduleGravity()
    {
        gravityAt = Math.Min(75, Now + System.Random.Shared.Next(5, 11));
        nextGravity = ArenaPhysics.Gravity(System.Random.Shared.Next(100));
        warned = false;
    }

    private void GravityTick()
    {
        if (!warned && gravityAt < 75 && Now >= gravityAt - 2)
        {
            ChaosChat.Global($"重力即将切换为 {nextGravity}");
            warned = true;
        }
        if (Now < gravityAt) return;
        gravity = nextGravity;
        if (Now < 75) ScheduleGravity();
        else
        {
            gravityAt = Now + 2;
            nextGravity = ArenaPhysics.Gravity(System.Random.Shared.Next(100));
        }
    }

    private void UpdatePlayer(CCSPlayerController p, Life state, CCSPlayerController[] live)
    {
        var pawn = p.PlayerPawn.Value!;
        var pressed = p.Buttons & ~state.Buttons;
        state.Buttons = p.Buttons;
        switch (game)
        {
            case 17:
                if (Air(pawn)) state.GroundSince = -1;
                else if (state.GroundSince < 0) state.GroundSince = Now;
                else if (Now - state.GroundSince >= .2) state.Pushes = 0;
                break;
            case 19:
                Skate(p, pawn, state);
                break;
            case 27:
                ApplyGravity(pawn, state);
                Float(p, pawn, state, pressed, live);
                break;
            case 28:
                Tint(pawn, Now < state.ZeusReady && (int)(Now * 8) % 2 == 0 ? System.Drawing.Color.Yellow : null);
                ChargeZeus(p, state);
                break;
            case 33:
                if (deck.Special(Now))
                {
                    if (deck.Current == "weapon_taser") ChargeZeus(p, state);
                    else if (deck.Current == "weapon_deagle" && pawn.WeaponServices?.ActiveWeapon.Value is { } gun)
                        CaorenCupWeaponAmmo.AddClip(gun, 7);
                }
                break;
            case 36:
                if (state.GrenadeDue > 0 && Now >= state.GrenadeDue)
                {
                    Grant(p, "weapon_hegrenade");
                    state.GrenadeDue = 0;
                }
                if ((pressed & (PlayerButtons.Attack | PlayerButtons.Attack2)) != 0 &&
                    pawn.WeaponServices?.ActiveWeapon.Value is { } weapon && Knife(weapon.DesignerName))
                    Volley(p, state);
                break;
            case 42:
                Tint(pawn, state.BuffUntil > Now ? System.Drawing.Color.Gold : null);
                if (state.ShotTick >= 0 && state.ShotTick != Server.TickCount)
                    CompleteShot(p, state);
                if (state.BuffUntil > Now && pawn.WeaponServices?.ActiveWeapon.Value is { } deagle)
                    CaorenCupWeaponAmmo.AddClip(deagle, 7);
                break;
        }
    }

    private void Skate(CCSPlayerController p, CCSPlayerPawn pawn, Life life)
    {
        var speed = life.Momentum.Length();
        if (speed < 1) return;
        var probe = Pos(pawn) + Vec.UnitZ * 16;
        var sweep = Trace.TraceHullShape(Native(probe),
            Native(probe + life.Momentum * Server.TickInterval + Vec.Normalize(life.Momentum) * 2),
            new(-15, -15, 0), new(15, 15, 32), pawn, new TraceOptions { InteractsWith = Masks.PlayerSolid });
        if (sweep.Fraction < 1 && Math.Abs(sweep.Normal.Z) < .65f && Now >= life.RamReady)
        {
            var normal = new Vec(sweep.Normal.X, sweep.Normal.Y, 0);
            if (Vec.Dot(life.Momentum, normal) < 0)
            {
                life.Momentum = Vec.Reflect(life.Momentum, Vec.Normalize(normal)) * .7f;
                life.RamReady = Now + .15;
                if (speed > 400 && Now >= life.DamageReady)
                {
                    life.DamageReady = Now + 1;
                    var killer = life.PushedUntil > Now ? new CHandle<CCSPlayerController>(life.LastPusher).Value : null;
                    bool pushed = Participant(killer) && killer!.TeamNum != p.TeamNum;
                    collisionVictim = pushed ? Key(p) : 0;
                    context.Evidence.Add(p, "wallHits");
                    try { context.Hit(pushed ? killer! : p, pawn, ArenaPhysics.CrashDamage(speed), origin: new("crash")); }
                    finally { collisionVictim = 0; }
                    if (!Alive(p)) return;
                }
            }
        }
        pawn.Teleport(null, null, new Vector(life.Momentum.X, life.Momentum.Y, pawn.AbsVelocity.Z));
    }

    private void Float(CCSPlayerController p, CCSPlayerPawn pawn, Life life, PlayerButtons pressed,
        CCSPlayerController[] live)
    {
        if (!Air(pawn))
        {
            life.HoverUntil = 0;
            if (!life.Diving) return;
            life.Diving = false;
            foreach (var target in live)
            {
                if (!Alive(target) || target.TeamNum == p.TeamNum) continue;
                var enemy = target.PlayerPawn.Value!;
                if (Vec.DistanceSquared(Pos(pawn), Pos(enemy)) > 200 * 200) continue;
                if (enemy.AbsVelocity.Z < 360) context.Evidence.Add(target, "controlled");
                enemy.AbsVelocity.Z = Math.Max(enemy.AbsVelocity.Z, 360);
            }
            return;
        }
        if ((pressed & PlayerButtons.Duck) != 0 && Now >= life.DiveReady)
        {
            life.Diving = true;
            life.HoverUntil = 0;
            life.DiveReady = Now + 4;
        }
        if (life.Diving) pawn.AbsVelocity.Z = -1000;
        else
        {
            if ((pressed & PlayerButtons.Jump) != 0 && Now >= life.HoverReady)
            {
                life.HoverUntil = Now + 2;
                life.HoverReady = Now + 5;
            }
            if (life.HoverUntil > Now) pawn.AbsVelocity.Z = 0;
        }
    }

    internal override void Damaged(CCSPlayerPawn pawn, CTakeDamageInfo info, CTakeDamageResult? result)
    {
        if (!Active || game is not (17 or 19) || context.Scripted ||
            result is not { Handle: not 0, HealthLost: > 0, WasDamageSuppressed: false } ||
            Owner(pawn) is not { } victim || !Alive(victim) || Attacker(info) is not { } source ||
            !Participant(source) || source.TeamNum == victim.TeamNum ||
            !lives.TryGetValue(Key(victim), out var life) || source.PlayerPawn.Value?.AbsOrigin is not { } from) return;
        var delta = Pos(pawn) - VecOf(from);
        delta.Z = 0;
        var direction = delta.LengthSquared() > 1 ? Vec.Normalize(delta) : Vec.Zero;
        if (game == 19)
        {
            if (direction != Vec.Zero) context.Evidence.Add(victim, "controlled");
            life.Momentum = ArenaPhysics.Limit(life.Momentum + direction * 220, 850);
            life.LastPusher = Key(source);
            life.PushedUntil = Now + 3;
        }
        else if ((info.BitsDamageType & DamageTypes_t.DMG_BULLET) != 0 &&
            CaorenCupDamageSources.IsGun(info.Ability.Value?.DesignerName ??
                source.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value?.DesignerName))
        {
            int lift = ArenaPhysics.Lift(life.Pushes, pawn.AbsVelocity.Z, Now >= life.NextLaunch);
            if (lift == 0) return;
            life.Pushes++;
            life.NextLaunch = Now + .6;
            life.GroundSince = -1;
            context.Evidence.Add(victim, "controlled");
            pawn.AbsVelocity.Z = lift;
        }
    }

    internal override CaorenCupPlayerEffects? Effects(CCSPlayerController player)
    {
        if (!Active || !Participant(player) || !lives.TryGetValue(Key(player), out var life)) return null;
        string id = Identity(player);
        return game switch
        {
            17 or 27 => new(id, 1) { AirPenaltyMultiplier = 0 },
            19 => new(id, 1, MovePenaltyMultiplier: 0),
            23 => new(id, 1, ExtraJumps: 3),
            33 => new(id, 1, SwitchSpeedPercent: 250, FireSpeedPercent: deck.FireRate(Now),
                RecoilMultiplier: deck.Special(Now) && deck.Current == "weapon_negev" ? 0 : 1),
            42 => new(id, 1, RecoilMultiplier: 0, FireSpeedPercent: Now < life.BuffUntil ? 200 : 100) { NoSpread = true },
            _ => null
        };
    }
}
