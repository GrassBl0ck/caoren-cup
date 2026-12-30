namespace Caoren.AbilityMode;

public sealed class UtilitySpecialistRoleHandler
{
    public const string ActiveKey = "utility_specialist.active";
    public const string FlashPenaltyKey = "utility_specialist.flash-penalty";
    private readonly HashSet<(string Seat, string Throw)> _refunded = new();

    public int GetGrenadeCapacity(AbilitySeatState seat, int baseCapacity)
    {
        var capacity = Math.Max(0, baseCapacity);
        return seat.AbilityId == "utility_specialist" ? (int)Math.Min(int.MaxValue, capacity * 5L) : capacity;
    }

    public bool CanCarryGrenade(AbilitySeatState seat, int typeCount, int totalCount, int typeLimit, int totalLimit) =>
        typeCount < GetGrenadeCapacity(seat, typeLimit) && totalCount < GetGrenadeCapacity(seat, totalLimit);

    public bool ObserveEnemyFlash(AbilitySeatState caster, AbilitySeatState target, float actualBlindSeconds, DateTimeOffset now)
    {
        if (caster.AbilityId != "utility_specialist" || caster.RosterTeam == target.RosterTeam
            || !float.IsFinite(actualBlindSeconds) || actualBlindSeconds < 2
            || actualBlindSeconds >= (DateTimeOffset.MaxValue - now).TotalSeconds) return false;
        var until = now.AddSeconds(actualBlindSeconds);
        if (!target.RecoverableUntil.TryGetValue(FlashPenaltyKey, out var previous) || previous < until)
            target.RecoverableUntil[FlashPenaltyKey] = until;
        return true;
    }

    public bool IsFlashPenaltyActive(AbilitySeatState target, DateTimeOffset now) =>
        target.RecoverableUntil.TryGetValue(FlashPenaltyKey, out var expires) && now < expires;

    public double GetDamageMultiplier(RoleDamageKind kind, string weapon)
    {
        if (kind == RoleDamageKind.Firearm) return 0.7;
        var isExplosiveOrIncendiary = weapon.Contains("hegrenade", StringComparison.Ordinal)
            || weapon.Contains("inferno", StringComparison.Ordinal) || weapon.Contains("molotov", StringComparison.Ordinal)
            || weapon.Contains("incgrenade", StringComparison.Ordinal) || weapon.Contains("incendiary", StringComparison.Ordinal);
        return (kind is RoleDamageKind.Grenade or RoleDamageKind.DamageOverTime) && isExplosiveOrIncendiary ? 1.15 : 1;
    }

    public AbilityEffectResult ActivateUltimate(AbilitySeatState seat, int charge, DateTimeOffset now)
    {
        if (seat.AbilityId != "utility_specialist") return AbilityEffectResult.Failed("WRONG_ROLE", "当前职业不是道具手。");
        if (charge < 10) return AbilityEffectResult.Failed("INSUFFICIENT_CHARGE", "道具手主动需要 10 点充能。");
        if (seat.RecoverableUntil.TryGetValue(ActiveKey, out var until) && until > now)
            return AbilityEffectResult.Failed("ALREADY_ACTIVE", "道具返还仍在生效。");
        seat.RecoverableUntil[ActiveKey] = now.AddSeconds(10);
        return AbilityEffectResult.Succeeded();
    }

    public bool TryBookRefund(AbilitySeatState seat, string throwId, string weapon, DateTimeOffset thrownAt) =>
        seat.AbilityId == "utility_specialist" && CaotaiCup.Contracts.CaotaiCupGrenadeSupply.Types.Contains(weapon)
        && seat.RecoverableUntil.TryGetValue(ActiveKey, out var until) && thrownAt < until
        && _refunded.Add((seat.SeatId, throwId));

    public void Clear(AbilitySeatState seat)
    {
        seat.RecoverableUntil.Remove(ActiveKey);
        seat.RecoverableUntil.Remove(FlashPenaltyKey);
        _refunded.RemoveWhere(entry => entry.Seat == seat.SeatId);
    }
}
