using CaotaiCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Memory;
using System.Runtime.InteropServices;

namespace CaotaiCup.Gamemodes.Chaos;

internal sealed class ChaosContext
{
    private readonly Func<string, IReadOnlyDictionary<string, decimal>, bool, Action?>? _features;
    private readonly List<Action> _undo;
    private readonly System.Diagnostics.Stopwatch _clock = new();
    private readonly double _duration;
    private int _scriptDepth;
    private uint _reboundTarget;
    internal readonly RoundHonor Honor;
    internal readonly ChaosSelection Pick;
    internal readonly ChaosEvidence Evidence;
    internal DamageOrigin Origin { get; private set; }
    internal bool Swapped { get; set; }
    internal readonly BladeScene Projectiles;
    internal RoundInventory Inventory { get; }
    internal double Time => _clock.Elapsed.TotalSeconds;
    internal double Remaining => Math.Max(0, _duration - Time);
    internal bool Playing { get; set; }
    internal bool Carnival { get; set; }
    internal bool Scripted => _scriptDepth > 0;
    internal bool Rebound(uint pawn) => pawn != 0 && pawn == _reboundTarget;
    internal bool Started { get; private set; }

    internal ChaosContext(ChaosSelection selection, RoundInventory inventory, List<Action> undo,
        Func<string, IReadOnlyDictionary<string, decimal>, bool, Action?>? features, IReadOnlySet<string> manual)
    {
        Inventory = inventory;
        _undo = undo;
        _features = features;
        _manual = manual;
        Pick = selection;
        Evidence = new(selection.Number, selection.Game.Win, selection.Items);
        Honor = new(selection.Game.Win, selection.Number);
        Projectiles = new(this);
        _duration = selection.Game.DurationSeconds ?? double.PositiveInfinity;
    }

    internal void Start()
    {
        Started = Playing = true;
        _clock.Start();
    }

    internal bool Advance()
    {
        if (!Started) return true;
        var rules = Utilities.GetGameRules();
        if (rules != null && (rules.MatchWaitingForResume || rules.TechnicalTimeOut ||
            rules.GamePaused || rules.TerroristTimeOutActive || rules.CTTimeOutActive))
        {
            _clock.Stop();
            return false;
        }
        _clock.Start();
        return true;
    }

    internal void Set(string name, decimal value)
    {
        if (NumericCvar.Read(name) != value || !NumericCvar.Available(name, value))
            _undo.Add(NumericCvar.Set(name, value));
    }

    private readonly IReadOnlySet<string> _manual;

    internal bool IsManual(string key) => _manual.Contains(key);

    internal Action Feature(string key, IReadOnlyDictionary<string, decimal> values) =>
        IsManual(key) ? static () => { } :
        _features?.Invoke(key, values, false) ?? throw new InvalidOperationException("未能启用轮盘能力：" + key);

    internal void Bonus(CCSPlayerController player, int points, string reason)
    {
        if (Playing && !Carnival) Honor.Bonus(player, points, reason);
    }

    internal void Points(CCSPlayerController player, int delta)
    {
        if (Playing && !Carnival) Honor.Points(player, delta);
    }

    internal void HealCredit(CCSPlayerController healer, CCSPlayerController target, int before, int after)
    {
        if (!Playing || Carnival) return;
        Honor.Heal(healer, target, before, after);
        Evidence.Heal(healer, target, after - before);
    }

    internal void Blade(CCSPlayerController player, int damage, float range) =>
        Projectiles.Cast(player, damage, range);

    internal void Hit(CCSPlayerController attacker, CCSPlayerPawn victim, int damage, bool reflected = false, DamageOrigin origin = default)
    {
        if (!Playing || damage <= 0 || !attacker.IsValid || !victim.IsValid || victim.Health <= 0) return;
        int size = Schema.GetClassSize("CTakeDamageInfo");
        int length = Schema.GetClassSize("CTakeDamageResult");
        var data = Marshal.AllocHGlobal(size);
        nint output = 0;
        var previous = _reboundTarget;
        var previousOrigin = Origin;
        try
        {
            _scriptDepth++;
            Origin = origin;
            _reboundTarget = reflected ? victim.EntityHandle.Raw : 0;
            output = Marshal.AllocHGlobal(length);
            Marshal.Copy(new byte[size], 0, data, size);
            Marshal.Copy(new byte[length], 0, output, length);
            var info = new CTakeDamageInfo(data);
            info.Attacker.Raw = info.Inflictor.Raw = attacker.PlayerPawn.Value is { IsValid: true }
                ? attacker.PlayerPawn.Raw : attacker.EntityHandle.Raw;
            info.Damage = damage;
            info.BitsDamageType = DamageTypes_t.DMG_GENERIC;
            info.DamageFlags |= TakeDamageFlags_t.DFLAG_IGNORE_ARMOR;
            Schema.SetSchemaValue(output, "CTakeDamageResult", "m_pOriginatingInfo", data);
            var result = new CTakeDamageResult(output);
            result.HealthBefore = victim.Health;
            result.HealthLost = result.TotalledHealthLost = damage;
            result.DamageDealt = result.PreModifiedDamage = result.TotalledDamageDealt = damage;
            VirtualFunctions.CBaseEntity_TakeDamageOld(victim, info, result);
        }
        finally
        {
            _scriptDepth--;
            Origin = previousOrigin;
            _reboundTarget = previous;
            Marshal.FreeHGlobal(output);
            Marshal.FreeHGlobal(data);
        }
    }
}
