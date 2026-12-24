using Vec = System.Numerics.Vector3;

namespace CaorenCup.Gamemodes.Chaos;

internal static class ModifierRules
{
    internal static float ReturnDelay(string weapon) => weapon switch
    {
        "weapon_hegrenade" => 5,
        "weapon_flashbang" => 8,
        "weapon_incgrenade" or "weapon_molotov" => 12,
        "weapon_decoy" => 16,
        "weapon_smokegrenade" => 22,
        _ => throw new ArgumentOutOfRangeException(nameof(weapon))
    };

    internal static int Percent(int maximum, int percent) => (int)Math.Ceiling(maximum * percent / 100d);
    internal static float BounceSpeed(float speed) => Math.Max(speed, Math.Min(600, speed * 1.1f));
    internal static float Impulse(int loss, bool pull) =>
        pull ? -Math.Min(350, 280 * loss / 50f) : Math.Min(480, 320 * loss / 50f);
    internal static int Gravity(double time) => (int)(time / 5) % 2 == 0 ? 300 : 1200;
    internal static int FireRate(double time) => (int)(time / 4) % 2 == 0 ? 60 : 180;
    internal static float Body(double time) => 0.975f - 0.275f * MathF.Cos((float)(Math.Tau * time / 6));
    internal static bool Charge(double since, double now, double ready) =>
        since >= 0 && now - since >= .8 && now >= ready;
    internal static bool TryAirJump(ref int jumps, float speed)
    {
        if (jumps >= 3 || speed >= 200) return false;
        jumps++;
        return true;
    }

    internal static bool TryPop(ref int count, ref double ready, float speed, double now, out float target)
    {
        target = count == 0 ? 250 : 160;
        if (count >= 2 || now < ready || speed >= target) return false;
        ready = now + .6;
        count++;
        return true;
    }

    internal static float ScaleDamage(float value, bool head, bool headOnly, bool armor, bool sprint)
    {
        if (headOnly && !head) return 0;
        if (armor) value *= head ? 2 : .25f;
        return sprint ? value * 1.5f : value;
    }

    internal static (int Total, int Temporary) Overheal(int hp, int maximum)
    {
        int added = Math.Min(100, Math.Max(0, maximum + 50 - hp));
        return (hp + added, Math.Min(added, Math.Max(0, hp + added - maximum)));
    }

    internal static bool CrossesDummy(Vec from, Vec to, Vec feet)
    {
        Vec direction = to - from;
        float length = direction.LengthSquared();
        if (length <= 0) return false;
        float t = Vec.Dot(feet + Vec.UnitZ * 36 - from, direction) / length;
        var delta = from + direction * Math.Clamp(t, 0, 1) - feet;
        return delta.Z is >= 0 and <= 72 && delta.X * delta.X + delta.Y * delta.Y <= 16 * 16;
    }
}

internal sealed class HealingWindow(int limit)
{
    private readonly Queue<(double When, int Amount)> _heals = [];
    private int _used;
    internal int Restore(double now, int amount, int missing)
    {
        while (_heals.TryPeek(out var prior) && prior.When + 1 <= now)
            _used -= _heals.Dequeue().Amount;
        int restored = Math.Clamp(Math.Min(amount, missing), 0, limit - _used);
        if (restored > 0)
        {
            _heals.Enqueue((now, restored));
            _used += restored;
        }
        return restored;
    }
}

internal sealed class ShieldWindow
{
    internal double Until { get; private set; }
    internal int Taken { get; private set; }
    internal float Limit(double now, float amount)
    {
        if (now >= Until)
        {
            Until = now + 1;
            Taken = 0;
        }
        return Math.Clamp(amount, 0, 65 - Taken);
    }
    internal void Commit(int lost) => Taken = Math.Clamp(Taken + lost, 0, 65);
}
