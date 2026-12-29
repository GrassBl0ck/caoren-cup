using System.Numerics;

namespace Caoren.AbilityMode;

public sealed record SnowGolemImpact(string CasterSeatId, string TargetSeatId, string LifeKey, Vector3 Impulse);

public sealed class SnowGolemRoleHandler
{
    public const string UltimateStateKey = "snow_golem.damage";
    private static readonly TimeSpan EnvironmentCreditWindow = TimeSpan.FromSeconds(5);
    private readonly Dictionary<(int Tick, string Caster, string Life), Hit> _pending = new();
    private readonly Dictionary<string, (string Source, DateTimeOffset At)> _lastKick = new(StringComparer.Ordinal);
    private sealed record Hit(string Target, Vector2 Direction, double RawDamage);

    public static double DurationSeconds(int charge) => 10 + (Math.Clamp(charge, 6, 12) - 6) * 5d / 3d;

    public AbilityEffectResult ActivateUltimate(AbilitySeatState seat, int charge, DateTimeOffset now)
    {
        if (seat.AbilityId != "snow_golem") return AbilityEffectResult.Failed("WRONG_ROLE", "当前职业不是雪傀儡。");
        if (charge < 6) return AbilityEffectResult.Failed("INSUFFICIENT_CHARGE", "雪傀儡主动至少需要 6 点充能。");
        if (IsUltimateActive(seat, now)) return AbilityEffectResult.Failed("ALREADY_ACTIVE", "雪傀儡主动已生效。");
        seat.RecoverableUntil[UltimateStateKey] = now.AddSeconds(DurationSeconds(charge));
        return AbilityEffectResult.Succeeded();
    }

    public bool IsUltimateActive(AbilitySeatState seat, DateTimeOffset now) =>
        seat.RecoverableUntil.TryGetValue(UltimateStateKey, out var until) && until > now;

    public double LifeDamageMultiplier(AbilitySeatState seat, RoleDamageKind damageKind, DateTimeOffset now) =>
        seat.AbilityId == "snow_golem" && damageKind == RoleDamageKind.Firearm && !IsUltimateActive(seat, now) ? 0 : 1;

    public void QueueHit(int tick, AbilitySeatState caster, AbilitySeatState target, Vector2 direction,
        double rawDamage, bool protectedTarget)
    {
        if (caster.AbilityId != "snow_golem" || caster.RosterTeam == target.RosterTeam || protectedTarget
            || target.CurrentLifeKey is not { Length: > 0 } life || !double.IsFinite(rawDamage) || rawDamage <= 0) return;
        var key = (tick, caster.SeatId, life);
        if (_pending.TryGetValue(key, out var hit)) _pending[key] = hit with { RawDamage = hit.RawDamage + rawDamage };
        else _pending.Add(key, new(target.SeatId, direction, rawDamage));
    }

    public int ApplyPending(int currentTick, DateTimeOffset now, Func<SnowGolemImpact, bool> apply)
    {
        var applied = 0;
        foreach (var key in _pending.Keys.Where(key => key.Tick < currentTick).OrderBy(key => key.Tick).ToArray())
        {
            var hit = _pending[key];
            _pending.Remove(key);
            if (_lastKick.TryGetValue(key.Life, out var prior) && now - prior.At < TimeSpan.FromMilliseconds(100)) continue;
            var direction = float.IsFinite(hit.Direction.X) && float.IsFinite(hit.Direction.Y) && hit.Direction.LengthSquared() > 0.0001f
                ? Vector2.Normalize(hit.Direction) : Vector2.Zero;
            var impulse = new Vector3(direction * (float)(hit.RawDamage * 8), (float)(hit.RawDamage * 5));
            if (!float.IsFinite(impulse.X) || !float.IsFinite(impulse.Y) || !float.IsFinite(impulse.Z)
                || !apply(new(key.Caster, hit.Target, key.Life, impulse))) continue;
            _lastKick[key.Life] = (key.Caster, now);
            applied++;
        }
        return applied;
    }

    public string? EnvironmentKillOwner(string? lifeKey, DateTimeOffset now, bool wasEnvironmentDamage) =>
        wasEnvironmentDamage && lifeKey is not null && _lastKick.TryGetValue(lifeKey, out var hit)
        && now >= hit.At && now - hit.At <= EnvironmentCreditWindow ? hit.Source : null;

    internal AbilityRewindKick[] CaptureRewindKicks(DateTimeOffset now) => _lastKick
        .Select(entry => new AbilityRewindKick(entry.Key, entry.Value.Source, now - entry.Value.At))
        .Where(kick => kick.Age >= TimeSpan.Zero && kick.Age <= EnvironmentCreditWindow).ToArray();

    internal void RestoreRewindKicks(IReadOnlyList<AbilityRewindKick> kicks, DateTimeOffset now)
    {
        // Hit groups in the discarded timeline have not yet fired, and must not apply a second impulse.
        ClearRound();
        foreach (var kick in kicks) _lastKick[kick.LifeKey] = (kick.CasterSeatId, now - kick.Age);
    }

    public void Clear(AbilitySeatState seat) => seat.RecoverableUntil.Remove(UltimateStateKey);

    public void ClearRound()
    {
        _pending.Clear();
        _lastKick.Clear();
    }
}
