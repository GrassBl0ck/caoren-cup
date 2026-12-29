namespace Caoren.AbilityMode;

public sealed class AssassinRoleHandler
{
    public const string ActiveStateKey = "assassin.active";
    internal const string StillReady = "assassin.passive-ready";
    internal const string Revealed = "assassin.revealed";

    public void ObserveMovement(AbilitySeatState seat, DateTimeOffset now, bool onGround, double speed)
    {
        if (seat.AbilityId != "assassin") return;
        if (!onGround || !double.IsFinite(speed) || speed >= 100)
            seat.RecoverableUntil.Remove(StillReady);
        else seat.RecoverableUntil.TryAdd(StillReady, now.AddMilliseconds(500));
    }

    public void ObserveActualHealthDamage(AbilitySeatState seat, int damage, DateTimeOffset now)
    {
        if (seat.AbilityId == "assassin" && damage > 0) seat.RecoverableUntil[Revealed] = now.AddSeconds(10);
    }

    public bool IsHidden(AbilitySeatState seat, DateTimeOffset now) =>
        seat.AbilityId == "assassin" && (IsActive(seat, now)
            || (seat.RecoverableUntil.TryGetValue(StillReady, out var ready) && ready <= now
                && (!seat.RecoverableUntil.TryGetValue(Revealed, out var revealed) || revealed <= now)));

    public double GetDamageMultiplier(AbilitySeatState seat, double signedFrontAngleDegrees) =>
        seat.AbilityId == "assassin" && Math.Abs(signedFrontAngleDegrees) >= 120 ? 2 : 1;

    public AbilityEffectResult ActivateUltimate(AbilitySeatState seat, int charge, DateTimeOffset now)
    {
        if (seat.AbilityId != "assassin") return AbilityEffectResult.Failed("WRONG_ROLE", "当前职业不是刺客。");
        if (charge < 12) return AbilityEffectResult.Failed("INSUFFICIENT_CHARGE", "刺客主动需要 12 点充能。");
        if (IsActive(seat, now)) return AbilityEffectResult.Failed("ALREADY_ACTIVE", "刺客主动隐身仍在生效。");
        seat.RoundTemporaryState[ActiveStateKey] = "1";
        seat.RecoverableUntil[ActiveStateKey] = now.AddSeconds(10);
        return AbilityEffectResult.Succeeded();
    }
    public bool IsActive(AbilitySeatState seat, DateTimeOffset now) => seat.RoundTemporaryState.ContainsKey(ActiveStateKey)
        && seat.RecoverableUntil.TryGetValue(ActiveStateKey, out var until) && until > now;

    public void EndUltimate(AbilitySeatState seat)
    {
        seat.RoundTemporaryState.Remove(ActiveStateKey);
        seat.RecoverableUntil.Remove(ActiveStateKey);
    }

    public void Clear(AbilitySeatState seat)
    {
        EndUltimate(seat);
        seat.RecoverableUntil.Remove(StillReady);
        seat.RecoverableUntil.Remove(Revealed);
    }
}
