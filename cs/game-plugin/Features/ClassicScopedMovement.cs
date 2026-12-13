using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Features;

internal sealed partial class ClassicScopedPresets
{
    private int _lastWave = -1;
    private long _waveSession;
    private float _lastGravity;

    internal static (int Phase, int TicksLeft) WaveClock(int elapsedTicks)
    {
        int elapsed = Math.Max(0, elapsedTicks);
        return (1 + elapsed / 600 % 36, 600 - elapsed % 600);
    }

    private void UpdateMovement(CCSPlayerController player, CCSPlayerPawn pawn, PlayerState s)
    {
        int id = s.Selection.Rule.Id;
        if (ClassicPresetRules.Gravity(s.Selection, Server.TickCount) is { } desired)
        {
            float world = ConVar.Find("sv_gravity")?.GetPrimitiveValue<float>() ?? 800f;
            // A zero-gravity world has no acceleration to scale. Never change it for bystanders.
            float scale = world != 0 ? desired / world : 0f;
            pawn.GravityScale = pawn.ActualGravityScale = scale;
            pawn.GravityDisabled = pawn.GravityActuallyDisabled = desired == 0;
            s.WrittenGravity = scale;
            s.WrittenDisabled = desired == 0;
            if (id == 25 && _plugin.Visuals is { } visuals && visuals.Rule("classic") == "M20")
            {
                var (phase, ticksLeft) = WaveClock(Server.TickCount - s.Selection.Tick);
                float actual = world == 0 ? 0 : desired;
                if (_waveSession != visuals.Generation || phase != _lastWave || actual != _lastGravity)
                {
                    _waveSession = visuals.Generation;
                    _lastWave = phase;
                    _lastGravity = actual;
                    visuals.Clock("classic", "gravity", Server.CurrentTime + ticksLeft * Server.TickInterval, actual, phase);
                }
            }
        }

        bool ground = (pawn.Flags & 1) != 0;
        if (pawn.MovementServices is { } movement && id is 15 or 17)
        {
            var m = movement.As<CCSPlayer_MovementServices>();
            float stamina = s.Stamina ?? m.Stamina;
            if (id == 17 && ground && !s.Grounded)
                stamina = Math.Min(100, stamina + Math.Max(0, -s.PreviousFallSpeed));
            stamina = Math.Max(0, stamina - (id == 15 ? 1 : 11) * Server.TickInterval);
            m.Stamina = stamina;
            s.Stamina = stamina;
        }
        var velocity = pawn.AbsVelocity;
        if (id == 16 && !ground) Bounce(pawn, s);
        if (id == 26 && ground)
        {
            // Keep horizontal momentum on ice; do not push into walls or through a stop.
            float previous = MathF.Sqrt(s.SlideX * s.SlideX + s.SlideY * s.SlideY);
            float current = MathF.Sqrt(velocity.X * velocity.X + velocity.Y * velocity.Y);
            if (s.Grounded && current > 1 && previous > current && velocity.X * s.SlideX + velocity.Y * s.SlideY > 0)
            {
                float ratio = previous / current;
                pawn.AbsVelocity.X *= ratio;
                pawn.AbsVelocity.Y *= ratio;
            }
            s.SlideX = velocity.X;
            s.SlideY = velocity.Y;
        }
        s.PreviousFallSpeed = velocity.Z;
        s.Grounded = ground;
    }

    private static void Bounce(CCSPlayerPawn pawn, PlayerState state)
    {
        if (Server.TickCount - state.LastBounceTick <= 2 || pawn.AbsOrigin is not { } origin) return;
        var v = pawn.AbsVelocity;
        float speed = MathF.Sqrt(v.X * v.X + v.Y * v.Y);
        if (speed < 35) return;
        var start = new Vector(origin.X, origin.Y, origin.Z + .5f);
        var end = new Vector(start.X + v.X * (Server.TickInterval * 1.5f), start.Y + v.Y * (Server.TickInterval * 1.5f), start.Z);
        var options = new TraceOptions { InteractsWith = Contents.Solid | Contents.PlayerClip | Contents.Window | Contents.WorldGeometry };
        var hit = Trace.TraceHullShape(start, end, pawn.Collision.Mins, pawn.Collision.Maxs, pawn, options);
        if (!hit.DidHit() || hit.IsAllSolid || Math.Abs(hit.Normal.Z) > .35f) return;
        var normal = hit.Normal;
        float along = v.X * normal.X + v.Y * normal.Y + v.Z * normal.Z;
        if (along >= 0) return;
        pawn.Teleport(null, null, new Vector(v.X - 2 * along * normal.X, v.Y - 2 * along * normal.Y, v.Z - 2 * along * normal.Z));
        state.LastBounceTick = Server.TickCount;
    }

    private HookResult Jump(EventPlayerJump e, GameEventInfo _)
    {
        if (e.Userid is not { IsValid: true } player || player.PlayerPawn.Value is not { IsValid: true } pawn)
            return HookResult.Continue;
        int id = Id(player);
        float? impulse = id switch { 18 => 680, 19 => 0, 20 or 21 => 600, 28 => 500, _ => null };
        if (impulse is not null)
        {
            var v = pawn.AbsVelocity;
            pawn.Teleport(null, null, new Vector(v.X, v.Y, impulse.Value));
        }
        return HookResult.Continue;
    }
}
