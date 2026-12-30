using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Caoren.AbilityMode;

public sealed record WitchStrike(AbilitySeatState Target, int Damage);
public sealed record WitchPoisonTick(string CasterSeatId, int Damage);

public sealed class WitchRoleHandler
{
    public const string MovementSource = "witch.poison";
    private const string PoisonKey = "witch.poison.state";
    private readonly ConditionalWeakTable<AbilitySeatState, CachedPoison> _cache = new();

    private sealed record Layer(string CasterSeatId, string? PeriodicSource);
    private sealed record Poison(string LifeKey, Layer[] Layers, DateTimeOffset Expires, DateTimeOffset NextTick);
    private sealed record CachedPoison(string Saved, Poison State);

    public AbilityEffectResult CanActivate(AbilitySeatState seat, int charge)
    {
        if (seat.AbilityId != "witch") return AbilityEffectResult.Failed("WRONG_ROLE", "当前职业不是女巫。");
        return charge < 10 ? AbilityEffectResult.Failed("INSUFFICIENT_CHARGE", "女巫主动需要 10 点充能。")
            : AbilityEffectResult.Succeeded();
    }

    public bool ObserveHit(AbilitySeatState caster, AbilitySeatState target, int actualLifeDamage,
        string? periodicSource, DateTimeOffset now)
    {
        if (caster.AbilityId != "witch" || actualLifeDamage <= 0 || !target.IsAlive || target.CurrentLifeKey is null) return false;
        AddLayer(caster, target, periodicSource, now);
        return true;
    }

    public bool Deepen(AbilitySeatState caster, AbilitySeatState target, DateTimeOffset now)
    {
        if (!target.IsAlive || !IsPoisonedBy(caster, target, now)) return false;
        AddLayer(caster, target, periodicSource: null, now);
        return true;
    }

    private void AddLayer(AbilitySeatState caster, AbilitySeatState target, string? periodicSource, DateTimeOffset now)
    {
        var previous = Read(target);
        var active = previous is { } poison && poison.Expires > now ? poison : null;
        var layers = active?.Layers ?? [];
        var isDuplicate = periodicSource is not null
            && layers.Any(layer => layer.CasterSeatId == caster.SeatId && layer.PeriodicSource == periodicSource);
        if (layers.Length < 2 && !isDuplicate) layers = [..layers, new Layer(caster.SeatId, periodicSource)];
        Save(target, new(target.CurrentLifeKey!, layers, now.AddSeconds(10), active?.NextTick ?? now.AddSeconds(1)));
    }

    public bool IsPoisonedBy(AbilitySeatState caster, AbilitySeatState target, DateTimeOffset now) =>
        Read(target) is { } poison && poison.Expires > now && poison.Layers.Any(layer => layer.CasterSeatId == caster.SeatId);

    public double GetMovementMultiplier(AbilitySeatState target, DateTimeOffset now) =>
        Read(target) is { } poison && poison.Expires > now ? 1 - poison.Layers.Length * 0.15 : 1;

    public IReadOnlyList<WitchStrike> PlanUltimate(AbilityRolePlayer caster, IEnumerable<AbilityRolePlayer> targets,
        DateTimeOffset now, Func<AbilityRolePlayer, bool> canSee)
    {
        return targets.Where(target => target.IsAlive && target.Seat.RosterTeam != caster.Seat.RosterTeam
                && Vector3.DistanceSquared(caster.Position, target.Position) <= 1200 * 1200
                && IsPoisonedBy(caster.Seat, target.Seat, now) && canSee(target))
            .Select(target =>
            {
                var lost = Math.Max(0, target.RoleMaxHealth - target.BaseHealth);
                return new WitchStrike(target.Seat, lost == 0 ? 0 : Math.Max(1, (int)Math.Round(lost * 0.2, MidpointRounding.AwayFromZero)));
            }).ToArray();
    }

    public IReadOnlyList<WitchPoisonTick> TakeDueTicks(AbilitySeatState target, DateTimeOffset now)
    {
        if (Read(target) is not { } initial) return [];
        var next = initial.NextTick;
        if (next > now && initial.Expires > now) return [];
        var effects = new List<WitchPoisonTick>();
        while (next <= now && next <= initial.Expires)
        {
            effects.AddRange(initial.Layers.GroupBy(layer => layer.CasterSeatId, StringComparer.Ordinal)
                .Select(group => new WitchPoisonTick(group.Key, group.Count() * 2)));
            next = next.AddSeconds(1);
        }
        if (initial.Expires <= now) Clear(target);
        else Save(target, initial with { NextTick = next });
        return effects;
    }

    public void Clear(AbilitySeatState target)
    {
        target.RoundTemporaryState.Remove(PoisonKey);
        _cache.Remove(target);
    }

    private Poison? Read(AbilitySeatState target)
    {
        if (!target.RoundTemporaryState.TryGetValue(PoisonKey, out var raw)) return null;
        if (_cache.TryGetValue(target, out var cached) && cached.Saved == raw)
            return cached.State.LifeKey == target.CurrentLifeKey ? cached.State : null;
        var parsed = ReadPoison(raw);
        if (parsed is null || parsed.LifeKey != target.CurrentLifeKey) return null;
        _cache.AddOrUpdate(target, new(raw, parsed));
        return parsed;
    }

    internal static void RebasePoisonClock(Dictionary<string, string> temporary, TimeSpan offset)
    {
        if (!temporary.TryGetValue(PoisonKey, out var raw) || ReadPoison(raw) is not { } poison) return;
        temporary[PoisonKey] = JsonSerializer.Serialize(poison with
        {
            Expires = AbilityRewindRoleClock.Shift(poison.Expires, offset),
            NextTick = AbilityRewindRoleClock.Shift(poison.NextTick, offset),
        });
    }

    private static Poison? ReadPoison(string raw)
    {
        try
        {
            var parsed = JsonSerializer.Deserialize<Poison>(raw);
            return parsed is { Layers: { Length: > 0 and <= 2 } }
                && parsed.Expires - parsed.NextTick <= TimeSpan.FromSeconds(10) ? parsed : null;
        }
        catch (JsonException) { return null; }
    }

    private void Save(AbilitySeatState target, Poison state)
    {
        var raw = JsonSerializer.Serialize(state);
        target.RoundTemporaryState[PoisonKey] = raw;
        _cache.AddOrUpdate(target, new(raw, state));
    }
}
