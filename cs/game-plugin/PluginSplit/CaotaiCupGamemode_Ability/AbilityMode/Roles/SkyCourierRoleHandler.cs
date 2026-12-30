using System.Numerics;

namespace Caoren.AbilityMode;

public sealed class SkyCourierRoleHandler
{
    private const string ActiveKey = "sky_courier.active";
    public bool CanAirJump(AbilitySeatState seat) => seat.AbilityId == "sky_courier";
    public bool IsPrepared(AbilitySeatState seat) => CanAirJump(seat) && seat.RoundTemporaryState.ContainsKey(ActiveKey);

    public double IncomingMultiplier(AbilitySeatState seat, bool isTrueDamage, bool airborne, bool fall) =>
        !CanAirJump(seat) || isTrueDamage ? 1 : fall ? 0 : airborne ? 0.7 : 1;

    public AbilityEffectResult ActivateUltimate(AbilitySeatState seat, int charge)
    {
        if (!CanAirJump(seat)) return AbilityEffectResult.Failed("WRONG_ROLE", "当前职业不是超级飞侠。");
        if (charge < 8) return AbilityEffectResult.Failed("INSUFFICIENT_CHARGE", "超级飞侠主动至少需要 8 点充能。");
        if (IsPrepared(seat)) return AbilityEffectResult.Failed("ALREADY_ACTIVE", "已进入传送准备状态。");
        seat.RoundTemporaryState[ActiveKey] = "1";
        return AbilityEffectResult.Succeeded();
    }
    public AbilityPrototypeResult TryTeleport(
        AbilitySeatState seat, Vector3 landing, Func<Vector3, Vector3?> safePoint, Func<Vector3, bool> teleport)
    {
        if (!IsPrepared(seat) || !seat.IsAlive) return new(false, "TELEPORT_NOT_PREPARED", "当前没有可用的传送准备状态。");
        var target = AbilityLandingSearch.Find(landing, safePoint);
        if (target is not { } position || !teleport(position))
            return new(false, "SAFE_TELEPORT_REJECTED", "附近没有安全落点；仍可用下一枚诱饵弹重试。");
        Clear(seat);
        return new(true);
    }

    public void Clear(AbilitySeatState seat) => seat.RoundTemporaryState.Remove(ActiveKey);
}
