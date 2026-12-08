namespace CaorenCup.Gamemodes.Infection;

// Independent of CSS so timing/ownership can be tested with real round policy.
internal static class InfectionReloadWindow
{
    internal readonly record struct Attack(int Tick, float Fraction)
    {
        internal bool Valid => float.IsFinite(Fraction) && Fraction is >= 0 and < 1;
        internal double Left(int tick) => (long)Tick - tick + (double)Fraction;
    }

    internal readonly record struct Gates(Attack Primary, Attack Secondary, float Pawn)
    {
        internal double PawnLeft(float time, float interval) => ((double)Pawn - time) / interval;
        internal double FirstUnlock(int tick, float time, float interval) =>
            Math.Min(Math.Min(Primary.Left(tick), Secondary.Left(tick)), PawnLeft(time, interval));
        internal double PrimaryUnlock(int tick, float time, float interval) =>
            Math.Max(Primary.Left(tick), PawnLeft(time, interval));
    }

    internal readonly record struct Lease(Gates Baseline, Gates Native, Gates Owned)
    {
        internal bool HasLiveOwnership(Gates current, int tick, float time) =>
            current.Primary == Owned.Primary && Owned.Primary.Left(tick) > 0 ||
            current.Secondary == Owned.Secondary && Owned.Secondary.Left(tick) > 0 ||
            current.Pawn == Owned.Pawn && Owned.Pawn > time;

        internal Gates Undo(Gates current, int tick, float time, bool sameActive, bool reloading)
        {
            Attack Restore(Attack now, Attack ours, Attack stock, Attack baseline) =>
                now == ours && stock.Left(tick) > 0 ? reloading ? stock : baseline : now;
            return new(Restore(current.Primary, Owned.Primary, Native.Primary, Baseline.Primary),
                Restore(current.Secondary, Owned.Secondary, Native.Secondary, Baseline.Secondary),
                current.Pawn == Owned.Pawn && Native.Pawn > time ? sameActive && reloading ? Native.Pawn : Baseline.Pawn : current.Pawn);
        }
    }

    internal static Lease? TryLease(Gates before, Gates native, int tick, float time, float interval,
        float factor, Lease? prior = null)
    {
        if (factor is not (0.9f or 0.8f or 0.7f) || !float.IsFinite(time) || !float.IsFinite(interval) || interval <= 0 ||
            !before.Primary.Valid || !before.Secondary.Valid || !native.Primary.Valid || !native.Secondary.Valid ||
            !float.IsFinite(before.Pawn) || !float.IsFinite(native.Pawn)) return null;
        bool Free(double left, bool ours) => left <= 0 || ours && left <= 1;
        if (!Free(before.Primary.Left(tick), before.Primary == prior?.Owned.Primary) ||
            !Free(before.Secondary.Left(tick), before.Secondary == prior?.Owned.Secondary) ||
            !Free(before.PawnLeft(time, interval), before.Pawn == prior?.Owned.Pawn)) return null;
        double p = native.Primary.Left(tick), s = native.Secondary.Left(tick), w = native.PawnLeft(time, interval);
        if (p <= 0 || s <= 0 || w <= 0 || Math.Max(p, Math.Max(s, w)) - Math.Min(p, Math.Min(s, w)) > 1 ||
            native.Primary == before.Primary || native.Secondary == before.Secondary || native.Pawn == before.Pawn) return null;

        // Exact decimal policy before ceiling, not e.g. 0.9f rounded in either direction.
        double f = factor == .9f ? .9d : factor == .8f ? .8d : .7d;
        double a = Math.Ceiling(p * f), b = Math.Ceiling(s * f), c = Math.Ceiling(w * f);
        float pawn = (float)(time + c * interval);
        if (Math.Min(a, Math.Min(b, c)) <= 2 || a >= p || b >= s || c >= w || tick + a > int.MaxValue || tick + b > int.MaxValue ||
            !float.IsFinite(pawn) || pawn <= time || pawn >= native.Pawn) return null;
        var baseline = prior is { } prev ? new Gates(
            before.Primary == prev.Owned.Primary ? prev.Baseline.Primary : before.Primary,
            before.Secondary == prev.Owned.Secondary ? prev.Baseline.Secondary : before.Secondary,
            before.Pawn == prev.Owned.Pawn ? prev.Baseline.Pawn : before.Pawn) : before;
        return new(baseline, native, new(new((int)(tick + a), 0), new((int)(tick + b), 0), pawn));
    }

    internal static bool Stage(bool wasReloading, bool reloading, bool continued, bool reloadAnim,
        int deltaClip, float oldStamp, float stamp) => reloading && (!wasReloading || continued && reloadAnim &&
            (deltaClip == 1 || deltaClip == 0 && float.IsFinite(stamp) && oldStamp != stamp));
}

// A suspend or round/map boundary invalidates the half-frame, even if the engine tick did not advance.
internal sealed class InfectionReloadFence
{
    private int? _tick;
    private InfectionRoundId? _round;
    internal void Open(int tick, InfectionRoundId round) => (_tick, _round) = (tick, round);
    internal void Clear() => (_tick, _round) = (null, null);
    internal bool Consume(int tick, InfectionRoundId round)
    {
        bool matches = _tick == tick && ReferenceEquals(_round, round);
        Clear();
        return matches;
    }
}
