using System.Globalization;
using System.Numerics;

namespace Caoren.AbilityMode;

public sealed class GlassCannonRoleHandler
{
    private const string ArmedKey = "glass_cannon.armed";
    private const int Radius = 1000;
    private const int ArmedRounds = 3;
    public sealed record ExplosionHit(AbilityRolePlayer Target, int Damage);

    public int GetRoleMaxHealth(AbilitySeatState seat, int original) => seat.AbilityId == "glass_cannon" ? 10 : original;
    public double GetFirearmMultiplier(AbilitySeatState seat) => seat.AbilityId == "glass_cannon" ? 3 : 1;
    public AbilityEffectResult ActivateUltimate(AbilitySeatState seat, int charge)
    {
        if (seat.AbilityId != "glass_cannon") return AbilityEffectResult.Failed("WRONG_ROLE", "当前职业不是玻璃大炮。");
        if (charge < 10) return AbilityEffectResult.Failed("INSUFFICIENT_CHARGE", "玻璃大炮主动至少需要 10 点充能。");
        if (seat.CrossRoundState.ContainsKey(ArmedKey)) return AbilityEffectResult.Failed("ALREADY_ACTIVE", "死亡爆炸已处于准备状态。");
        seat.CrossRoundState[ArmedKey] = ArmedRounds.ToString(CultureInfo.InvariantCulture);
        return AbilityEffectResult.Succeeded();
    }

    public void OnRoundEnded(AbilitySeatState seat)
    {
        if (!seat.CrossRoundState.TryGetValue(ArmedKey, out var raw)) return;
        if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out var remaining) || remaining <= 1)
            Clear(seat);
        else seat.CrossRoundState[ArmedKey] = (remaining - 1).ToString(CultureInfo.InvariantCulture);
    }

    public IReadOnlyList<ExplosionHit> OnFormalDeath(
        AbilitySeatState seat, Vector3 origin, IEnumerable<AbilityRolePlayer> targets, Func<AbilityRolePlayer, bool> canHit)
    {
        if (seat.AbilityId != "glass_cannon" || !seat.CrossRoundState.Remove(ArmedKey)) return [];
        return targets.Where(target => target.IsAlive && target.IsConnected && target.Seat.RosterTeam != seat.RosterTeam
                && Vector3.DistanceSquared(origin, target.Position) <= Radius * Radius && canHit(target))
            .Select(target =>
            {
                var total = Math.Max(0L, (long)target.BaseHealth + target.TemporaryHealth);
                return new ExplosionHit(target, (int)Math.Min(total * 4 / 5, Math.Min(int.MaxValue, Math.Max(0, total - 1))));
            }).Where(hit => hit.Damage > 0).ToArray();
    }

    public void Clear(AbilitySeatState seat) => seat.CrossRoundState.Remove(ArmedKey);
}
