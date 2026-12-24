using System.Drawing;
using CaorenCup.Contracts;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;

namespace CaorenCup.Gamemodes.Random;

internal readonly record struct LegacyBonus(int Stacks, int Health, int Speed, float Damage)
{
    internal LegacyBonus Add(int level) => Stacks >= 4 || level <= 0 ? this :
        new(Stacks + 1, Health + (level == 1 ? 25 : 40), Speed + (level == 1 ? 15 : 25),
            Damage + (level == 1 ? .1f : .15f));
}

internal sealed class DuelWindow
{
    private readonly HashSet<string> _activated = new(StringComparer.Ordinal);
    private string? _first, _second;
    private int _scans;
    private bool _spent;
    public float End { get; private set; }

    public bool Enter(string first, string second, bool left, bool right, float now)
    {
        if (_first == first && _second == second) return false;
        Leave();
        _first = first;
        _second = second;
        if (_spent || !left && !right) return false;
        _spent = true;
        if (left) _activated.Add(first);
        if (right) _activated.Add(second);
        End = now + 8;
        return true;
    }

    public bool Scan(float now)
    {
        if (End == 0 || now >= End || _scans >= 3 || now < End - 8 + 3 * _scans) return false;
        _scans++;
        return true;
    }

    public bool Boosted(string id, double now) => now < End && _activated.Contains(id);

    public void Leave()
    {
        if (_first == null) return;
        _first = _second = null;
        _scans = 0;
        End = 0;
        _activated.Clear();
    }

    public void Reset()
    {
        Leave();
        _spent = false;
    }
}

internal sealed class KnockupWindow
{
    private float _older = float.NegativeInfinity, _latest = float.NegativeInfinity;
    public bool Available(float now) => now >= _older + 2;
    public void Record(float now) => (_older, _latest) = (_latest, now);
}

internal static class CombatAmounts
{
    public static bool Rewind(int lost, int maximum) =>
        maximum > 0 && lost >= Math.Min(25, Math.Ceiling(maximum / 5d));

    public static int Emergency(int health, int maximum) =>
        health > 0 && health <= maximum / 4 ? (maximum + 3) / 4 : 0;

    public static int Drain(int lost, int previous, int missing) =>
        Math.Max(0, Math.Min(lost, Math.Min(200 - previous, missing)));

    public static int Pistol(int maximum) => Math.Clamp((int)MathF.Round(maximum * 0.05f), 1, 15);

    public static int Overheal(int amount, int restored, int previous, int maximum, bool halfLife)
    {
        var extra = Math.Min(200 - previous, amount - restored);
        return Math.Max(0, halfLife ? extra : Math.Min(extra, RandomThirdRules.NormalHealthCap - maximum));
    }

    public static bool UpdateBleed(int current, int next) => next > 0 && next >= current;
}

internal sealed class ChargeShield(int level)
{
    public int Remaining { get; private set; } = RandomReferenceRules.ShieldCapacity(level);
    public float FlashUntil { get; private set; }
    private float _rechargeAt = float.PositiveInfinity;

    public float Absorb(float damage, float now)
    {
        if (damage <= 0 || !float.IsFinite(damage)) return damage;
        _rechargeAt = now + RandomReferenceRules.Tier(level, 6, 5, 4) + 1;
        var absorbed = Math.Min(Remaining, damage);
        if (absorbed > 0) FlashUntil = now + .4f;
        Remaining -= (int)MathF.Ceiling(absorbed);
        return damage - absorbed;
    }

    public void Tick(float now)
    {
        if (now < _rechargeAt) return;
        var seconds = 1 + (int)(now - _rechargeAt);
        Remaining = Math.Min(RandomReferenceRules.ShieldCapacity(level),
            Remaining + seconds * RandomReferenceRules.Tier(level, 15, 25, 50));
        _rechargeAt = Remaining == RandomReferenceRules.ShieldCapacity(level) ? float.PositiveInfinity :
            _rechargeAt + seconds;
    }
}

public sealed partial class CaorenCupRandomPlugin
{
    private readonly Dictionary<string, (int Level, ChargeShield Shield)> _shields = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (uint Pawn, float Until)> _reviveGrace = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (uint Pawn, float Until)> _drain = new(StringComparer.Ordinal);
    private readonly Dictionary<uint, KnockupWindow> _knockups = [];
    private readonly Dictionary<uint, float> _medicReady = [];
    private readonly Dictionary<string, float> _pistolReady = new(StringComparer.Ordinal);

    private readonly List<CHandle<CBeam>> _deathMarkers = [];

    // Native, short-lived warning lines remain visible without workshop decoration.
    // No attachment to a player; a cloak or weapon swap cannot move the marker.
    private void MarkDeathSite(Vector origin, bool revival)
    {
        try
        {
            _deathMarkers.RemoveAll(h => h.Value is not { IsValid: true });
            var radius = revival ? 22 : 180;
            var color = revival ? Color.LightSkyBlue : Color.Red;
            var start = new Vector(origin.X + radius, origin.Y, origin.Z + 3);
            for (int i = 1; i <= 12 && _deathMarkers.Count < 192; i++)
            {
                if (Utilities.CreateEntityByName<CBeam>("beam") is not { IsValid: true } beam) break;
                _deathMarkers.Add(new(beam.EntityHandle.Raw));
                var angle = MathF.Tau * i / 12;
                beam.Teleport(start);
                beam.EndPos.X = origin.X + radius * MathF.Cos(angle);
                beam.EndPos.Y = origin.Y + radius * MathF.Sin(angle);
                beam.EndPos.Z = origin.Z + 3;
                beam.BeamType = BeamType_t.BEAM_POINTS;
                beam.RenderMode = RenderMode_t.kRenderTransAlpha;
                beam.Render = color;
                beam.Width = beam.EndWidth = 2;
                beam.DispatchSpawn();
                beam.Damage = 0;
                beam.TurnedOff = false;
                if (beam.Collision is { } collision) collision.SolidType = SolidType_t.SOLID_NONE;
                beam.AddEntityIOEvent("Kill", delay: .8f);
                start = SnapshotReferencePosition(beam.EndPos);
                if (!revival && i == 1) beam.EmitSound("C4.Beep");
            }
        }
        catch (Exception error)
        {
            Logger.LogDebug(error, "随机乱斗阵亡点提示未完成");
        }
    }

    private void ResetCombatState()
    {
        foreach (var handle in _deathMarkers)
            if (handle.Value is { IsValid: true } beam) beam.Remove();
        _deathMarkers.Clear();
        _shields.Clear();
        _reviveGrace.Clear();
        _drain.Clear();
        _knockups.Clear();
        _medicReady.Clear();
        _pistolReady.Clear();
    }

    private void ResetCombatUsage(CCSPlayerController player, string key)
    {
        string id = Id(player);
        if (key is "" or ReferenceBuffs.StableArmor) _shields.Remove(id);
        if (key is "" or "lifesteal") _drain.Remove(id);
        if (key is "" or RandomCatalog.PistolMaster) _pistolReady.Remove(id);
    }

    private ChargeShield? Shield(string id)
    {
        int level = _match.Level(id, ReferenceBuffs.StableArmor);
        if (level == 0) return null;
        if (!_shields.TryGetValue(id, out var state) || state.Level != level)
            _shields[id] = state = (level, new(level));
        return state.Shield;
    }

    private bool ReviveProtected(CCSPlayerController player) =>
        _reviveGrace.TryGetValue(Id(player), out var protection) &&
        protection.Pawn == player.PlayerPawn.Raw && Server.CurrentTime < protection.Until;

    private bool ActivateLifesteal(CCSPlayerController player)
    {
        if (!player.PawnIsAlive || ReviveProtected(player)) return false;
        var until = Server.CurrentTime + 6;
        _drain[Id(player)] = (player.PlayerPawn.Raw, until);
        Status(VisualPlayer.From(player), "lifesteal", "active", until);
        return true;
    }

    private void Drain(CCSPlayerController attacker, int actual)
    {
        var id = Id(attacker);
        if (!_drain.TryGetValue(id, out var drain) || drain.Pawn != attacker.PlayerPawn.Raw ||
            drain.Until <= Server.CurrentTime || attacker.PlayerPawn.Value is not { Health: > 0 } pawn) return;
        var heal = CombatAmounts.Drain(actual, _match.Usage(id, "lifesteal", "recovery").Used, pawn.MaxHealth - pawn.Health);
        if (heal > 0) Effect(id, "lifesteal", 200, 0, () => Heal(pawn, heal, "lifesteal") > 0, heal, "recovery");
    }

    private void TickCombatState(CCSPlayerController player, float now)
    {
        var id = Id(player);
        if (Shield(id) is { } shield)
        {
            int before = shield.Remaining;
            shield.Tick(now);
            if (Capturing) _match.Combat(id, "healedShield", shield.Remaining - before, ReferenceBuffs.StableArmor);
            Status(VisualPlayer.From(player), ReferenceBuffs.StableArmor, "shield",
                shield.Remaining > 0 ? float.MaxValue : 0, value: shield.Remaining, world: true);
        }
        else if (_shields.Remove(id)) _visuals.End(player.PlayerPawn.Raw, ReferenceBuffs.StableArmor);
        if (_reviveGrace.TryGetValue(id, out var protection))
        {
            if (protection.Pawn != player.PlayerPawn.Raw || now >= protection.Until)
                _reviveGrace.Remove(id);
            else if (player.PlayerPawn.Value is { IsValid: true } pawn)
            {
                if (pawn.WeaponServices?.As<CCSPlayer_WeaponServices>() is { } weapons && weapons.NextAttack < protection.Until)
                {
                    weapons.NextAttack = protection.Until;
                    Utilities.SetStateChanged(pawn, "CBasePlayerPawn", "m_pWeaponServices");
                }
                if (pawn.IsDefusing) pawn.IsDefusing = false;
            }
        }
    }
}
