using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Gamemodes.Random;

internal sealed class DashBattery
{
    private int charges = 2;
    private float nextCharge;
    private float nextUse;

    internal (int Charges, float NextChargeAt, float ReadyAt) Status(float now)
    {
        while (charges < 2 && now >= nextCharge)
        {
            charges++;
            nextCharge = charges == 2 ? 0 : nextCharge + 3;
        }
        var ready = charges == 0 ? Math.Max(nextCharge, nextUse) : nextUse;
        return (charges, nextCharge, ready > now ? ready : 0);
    }

    internal bool Spend(float now)
    {
        if (Status(now).ReadyAt > now) return false;
        if (charges == 2) nextCharge = now + 3;
        charges--;
        nextUse = now + .25f;
        return true;
    }
}

internal sealed class RocketFuel
{
    internal float Remaining { get; private set; } = 1.5f;
    internal bool Thrusting { get; private set; }

    internal float Step(bool pressed, bool grounded, float seconds, float vertical, float gravity)
    {
        Thrusting = pressed && Remaining > 0 && seconds > 0;
        if (!pressed)
        {
            if (grounded) Remaining = Math.Min(1.5f, Remaining + seconds * 1.5f);
            return vertical;
        }
        if (Remaining <= 0 || seconds <= 0) return vertical;
        var used = Math.Min(seconds, Remaining);
        Remaining -= used;
        // The movement simulation still subtracts gravity during this step.
        return Math.Min(300, vertical + used * 600) + gravity * used;
    }
}

internal static class MotionRules
{
    internal static int RamDamage(float averageSpeed) =>
        Math.Clamp((int)MathF.Round(averageSpeed * .12f, MidpointRounding.AwayFromZero), 30, 90);

    internal static (float Radius, int Damage) Landing(int level, float fallDamage)
    {
        if (level < 1 || fallDamage < 10) return default;
        var radius = RandomReferenceRules.Tier(level, 3, 4, 5) * 39.3701f;
        var cap = RandomReferenceRules.Tier(level, 80, 120, 180);
        return (radius, Math.Min(cap, (int)MathF.Round(fallDamage * (1 + .5f * (level - 1)))));
    }
}

public sealed partial class CaorenCupRandomPlugin
{
    private readonly Dictionary<string, DashBattery> _dashBatteries = new();
    private readonly Dictionary<string, RocketFuel> _rocketFuel = new();
    private readonly Dictionary<uint, float> _swapProtection = new();

    private (int Charges, float NextChargeAt, float ReadyAt) DashStatus(string id, float now) =>
        _dashBatteries.TryGetValue(id, out var battery) ? battery.Status(now) : (2, 0, 0);

    private void TickRocket(CCSPlayerController player, CCSPlayerPawn pawn, float elapsed)
    {
        var id = Id(player);
        if (_match.Level(id, ReferenceBuffs.Rocket) == 0 ||
            pawn.MoveType != MoveType_t.MOVETYPE_WALK || _blackHoles.ContainsKey(player.PlayerPawn.Raw)) return;
        if (!_rocketFuel.TryGetValue(id, out var fuel)) _rocketFuel[id] = fuel = new();
        bool grounded = (pawn.Flags & (uint)PlayerFlags.FL_ONGROUND) != 0;
        bool pressed = (player.Buttons & PlayerButtons.Jump) != 0;
        if (!pressed || fuel.Remaining <= 0)
        {
            fuel.Step(pressed, grounded, elapsed, 0, 0);
            return;
        }
        var gravity = ConVar<float>.Find("sv_gravity")?.Value ?? 800f;
        var velocity = pawn.AbsVelocity;
        // Change velocity, never the position: the engine resolves walls and ceilings.
        // Step already caps the net vertical speed before compensating for engine gravity.
        velocity.Z = fuel.Step(true, grounded, elapsed, velocity.Z, gravity);
    }

    private void ApplyLandingShock(CCSPlayerController player, CCSPlayerPawn pawn, int level, float fallDamage)
    {
        var (radius, damage) = MotionRules.Landing(level, fallDamage);
        if (damage == 0 || pawn.AbsOrigin is not { } origin) return;
        Effect(Id(player), "soft_landing", int.MaxValue, 3, () =>
        {
            if (Capturing)
            {
                ActorStats(Id(player)).LandingKills = 0;
                _match.Combat(Id(player), "triggers", card: "soft_landing");
            }
            foreach (var other in Utilities.GetPlayers())
            {
                if (!other.PawnIsAlive || !Enemy(player, other) ||
                    other.PlayerPawn.Value is not { IsValid: true, AbsOrigin: { } at } target ||
                    Distance(origin, at) > radius) continue;
                var ray = Trace.TraceEndShape(new(origin.X, origin.Y, origin.Z + 8), new(at.X, at.Y, at.Z + 32), pawn);
                if (ray.IsAllSolid || ray.Fraction < .99f && ray.HitEntity()?.EntityHandle.Raw != target.EntityHandle.Raw) continue;
                DealBuffDamage(player, target, damage, card: "soft_landing");
                if (other.PawnIsAlive && target.IsValid) target.AbsVelocity.Z = Math.Max(target.AbsVelocity.Z, 302);
            }
            return true;
        });
    }
}
