using CaorenCup.Contracts;

namespace CaorenCup.Gamemodes.Random;

internal static class RandomOrdnance
{
    internal static double RefundChance(int level) => level switch
    {
        1 => .6, 2 => .8, >= 3 => .9, _ => 0
    };

    internal static float CorpseDelay(int level) => level switch
    {
        1 => 1.5f, 2 => 1.2f, _ => 1
    };

    internal static float FlashScale(int level) => level switch
    {
        1 => .7f, 2 => .4f, >= 3 => .1f, _ => 1
    };

    internal static (int Duration, int Radius, int Interval) Station(int level) => level switch
    {
        1 => (10, 200, 5), 2 => (15, 250, 5), _ => (20, 300, 4)
    };

    internal static float Recoil(int level) => level switch
    {
        1 => .5f, 2 => .2f, >= 3 => 0, _ => 1
    };

    internal static (float Move, float Sniper) Accuracy(int mobile, int sniper)
    {
        float run = mobile switch { 1 => .6f, >= 2 => .3f, _ => 1 };
        float scoped = sniper switch { 1 => .5f, 2 => .25f, >= 3 => 0, _ => 1 };
        return (Math.Min(run, scoped), scoped);
    }

    internal static int FireSpeed(string? weapon, int level)
    {
        if (!CaorenCupDamageSources.IsGun(weapon) ||
            weapon is "weapon_awp" or "weapon_ssg08" or "weapon_nova" or "weapon_sawedoff") return 100;
        return level switch { 1 => 125, 2 => 150, _ => 100 };
    }

    internal static bool TryRoot(Dictionary<uint, float> deadlines, uint target, float now)
    {
        if (deadlines.GetValueOrDefault(target) > now) return false;
        deadlines[target] = now + 2;
        return true;
    }

    internal static float DeviceForce(bool repel, float distance)
    {
        if (!float.IsFinite(distance) || distance < 1) return 0;
        if (repel) return 180 * Math.Max(0, 1 - distance / 240);
        return distance <= 220 ? -Math.Min(90, distance) : 0;
    }
}

// One ledger is shared by the original HE and all its forks. Apply only the
// increment that crossed the threshold; damage already credited cannot be reused.
internal sealed class BloodThrow(int level)
{
    private int _damage;

    public int Add(int lost)
    {
        var (threshold, maximum) = RandomSecondBatchRules.BloodHe(level);
        int previous = _damage > threshold ? _damage : 0;
        _damage += Math.Clamp(lost, 0, maximum - _damage);
        return _damage > threshold ? _damage - previous : 0;
    }
}

internal sealed class SmokeTrainPath
{
    private float _distance;
    private int _remaining = 3;
    public bool Done => _remaining == 0;

    public bool Step(float distance, float elapsed, bool walking)
    {
        if (Done || !walking || elapsed <= 0 || !float.IsFinite(distance) ||
            distance <= 0 || distance > 750 * elapsed + 1) return false;
        _distance += distance;
        if (_distance < 180) return false;
        _distance -= 180;
        _remaining--;
        return true;
    }
}
