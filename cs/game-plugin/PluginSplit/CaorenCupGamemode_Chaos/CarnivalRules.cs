using System.Numerics;

namespace CaorenCup.Gamemodes.Chaos;

internal static class CarnivalRules
{
    private static readonly int[] ImpactDamage = [10, 25, 45, 70, 100];
    private static readonly int[] Weights = [20, 15, 10, 15, 20, 20];
    internal static int Winner(int terrorists, int counterTerrorists) =>
        terrorists == counterTerrorists ? 0 : terrorists > counterTerrorists ? 2 : 3;

    internal static bool HideFrom(bool active, int team, int observerTeam) =>
        active && observerTeam is 2 or 3 && team != observerTeam;

    internal static bool LethalIceHit(int before, int after, float damage, bool suppressed) =>
        !suppressed && before > 0 && after == 1 && float.IsFinite(damage) && damage >= before;

    internal static bool BreaksCloak(bool quiet, bool jumping, bool running, bool attack, bool defusing) =>
        attack || defusing || (!quiet && (jumping || running));

    internal const double GazeSeconds = .4;
    internal static double Focus(double progress, double dt, bool head) =>
        Math.Min(GazeSeconds, progress + Math.Clamp(dt, 0, .05) * (head ? 4 : 1));

    internal static double LightDuration(int light, double random) => light switch
    {
        0 => 6 + 3 * random,
        1 => 2,
        _ => 2 + 2 * random
    };

    internal static double RewindInterval(double random) => 4 + 4 * random;
    internal static double RewindAge(double random) => .2 + random;

    internal static bool Crash(double charge, bool reversed, bool obstruction, double speed) =>
        charge >= 350 && (reversed || obstruction && speed < charge * .65);

    internal static bool CanBounce(double age, double cooldown, bool enemy, bool jump, bool grounded) =>
        grounded && age >= .6 && age < 5.6 && cooldown <= 0 && (enemy || jump);

    internal static Vector3 DiveVelocity(bool heavy, Vector3 aim, Vector3 facing)
    {
        if (heavy) return -Vector3.UnitZ * 1200;
        // Keep a downward component when aiming ahead; looking down steepens the dive.
        float downward = Math.Clamp(-aim.Z, .45f, .98f);
        return (facing * MathF.Sqrt(1 - downward * downward) - Vector3.UnitZ * downward) * 1110;
    }

    internal static bool CanDiveHit(bool hitSinceLanding, bool reciprocalHit) =>
        !hitSinceLanding && !reciprocalHit;

    // CS2 imports some meshes with their long axis along X instead of Y.
    internal static float BoardYaw(float yaw, float xSize, float ySize) =>
        xSize > ySize ? yaw + 90 : yaw;

    internal static bool InsideBoard(float lateral, float normal, float bottom, bool half, float padding)
    {
        return Math.Abs(lateral) < (half ? 100 : 80) + padding && Math.Abs(normal) < 6 + padding &&
            bottom > -73 && bottom < (half ? 42 : 96);
    }

    internal static int HitBoard(int hp, float damage) =>
        !float.IsFinite(damage) || damage <= 0 ? hp : Math.Max(0, hp - (int)Math.Ceiling(Math.Min(hp, damage)));

    internal static int Collision(double speed)
    {
        if (speed < 350) return 0;
        double value = (Math.Min(speed, 750) - 350) / 100;
        int lower = Math.Min(3, (int)value);
        double damage = ImpactDamage[lower] + (ImpactDamage[lower + 1] - ImpactDamage[lower]) * (value - lower);
        return (int)Math.Round(damage, MidpointRounding.AwayFromZero);
    }

    internal static int NextGear(int current, Random rng)
    {
        int roll = rng.Next(100 - Weights[current]);
        for (int i = 0; i < Weights.Length; i++)
            if (i != current && (roll -= Weights[i]) < 0) return i;
        throw new InvalidOperationException("倍速权重不完整");
    }

    internal static int RentalUnits(double elapsed) => Math.Clamp(1 + (int)Math.Floor(elapsed * 10), 1, 80);

    internal static int SmallT(int t, int ct, Random rng)
    {
        int total = (t + ct) / 2;
        return Math.Clamp(total / 2 + total % 2 * rng.Next(2), Math.Max(1, total - ct + 1), Math.Min(t - 1, total - 1));
    }
}
