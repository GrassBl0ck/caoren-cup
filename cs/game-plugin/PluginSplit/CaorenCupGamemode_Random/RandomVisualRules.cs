namespace CaorenCup.Gamemodes.Random;

internal static class RandomVisualRules
{
    public static bool RamReady(double now, double since, BuffUsage usage) =>
        since > 0 && now - since >= 1.2 && usage.Used + usage.Pending < 2 && now >= usage.NextAllowed;

    public static float BleedUntil(float next, int ticks) => next + ticks - 1;

    public static bool BlockFeedback(int hitGroup, float damage, bool hidden, bool blinded, bool clear, bool smoke) =>
        hitGroup is >= 2 and <= 7 && damage > 0 && !hidden && !blinded && clear && !smoke;

    public static bool Arrived(float distance) => distance is >= 0 and < 1;
}
