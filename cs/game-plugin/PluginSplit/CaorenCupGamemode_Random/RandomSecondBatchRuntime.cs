using System.Globalization;
using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Memory;
using CounterStrikeSharp.API.Modules.Memory.DynamicFunctions;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;

namespace CaorenCup.Gamemodes.Random;

public sealed partial class CaorenCupRandomPlugin
{
    private sealed record BloodGrenade(string Owner, uint Pawn, int Level)
    {
        public BloodThrow Damage { get; } = new(Level);
    }

    private sealed record Opening(bool DealtFirst, float Until);
    private sealed class BlackHoleState(CCSPlayerPawn pawn, byte side, float expires)
    {
        public readonly CHandle<CCSPlayerPawn> Pawn = new(pawn.EntityHandle.Raw);
        public readonly MoveType_t MoveType = pawn.MoveType;
        public readonly MoveType_t ActualMoveType = pawn.ActualMoveType;
        public readonly byte Side = side;
        public readonly bool DuckOverride = pawn.MovementServices!.As<CCSPlayer_MovementServices>().DuckOverride;
        public readonly float LethalAt = expires - 38;
        public float Expires = expires;
        public int Kills;
    }

    private readonly Dictionary<uint, (float When, BloodGrenade Grenade)> _bloodThrows = new();
    private readonly Dictionary<uint, BloodGrenade> _bloodGrenades = new();
    private readonly Dictionary<uint, int> _knifeContact = new();
    private readonly Dictionary<uint, (float Until, int Stacks)> _knifeBoost = new();
    private readonly Dictionary<string, Opening> _openings = new(StringComparer.Ordinal);
    private readonly Dictionary<uint, BlackHoleState> _blackHoles = new();
    private readonly HashSet<uint> _blackHoleExecutions = [];
    private bool _pistolAcquireHooked, _pistolUseHooked;

    private void RegisterSecondBatchWeapons()
    {
        try
        {
            VirtualFunctions.CCSPlayer_ItemServices_CanAcquireFunc.Hook(OnPistolMasterAcquire, HookMode.Pre);
            _pistolAcquireHooked = true;
            VirtualFunctions.CCSPlayer_WeaponServices_CanUseFunc.Hook(OnRestrictedWeaponUse, HookMode.Pre);
            _pistolUseHooked = true;
        }
        catch (Exception error)
        {
            Logger.LogError(error, "随机乱斗个人武器限制接口未加载");
        }
    }

    private void UnregisterSecondBatchWeapons()
    {
        if (_pistolAcquireHooked) VirtualFunctions.CCSPlayer_ItemServices_CanAcquireFunc.Unhook(OnPistolMasterAcquire, HookMode.Pre);
        if (_pistolUseHooked) VirtualFunctions.CCSPlayer_WeaponServices_CanUseFunc.Unhook(OnRestrictedWeaponUse, HookMode.Pre);
    }

    private static bool PrimaryWeapon(CCSWeaponBaseVData? data) =>
        data is { Handle: not 0, GearSlot: gear_slot_t.GEAR_SLOT_RIFLE };

    private static bool IsKnife(string name) => name.Contains("knife", StringComparison.Ordinal) ||
        name.Contains("bayonet", StringComparison.Ordinal);

    private HookResult OnPistolMasterAcquire(DynamicHook hook)
    {
        if (!IsRunning || !_match.RoundOpen ||
            Controller(hook.GetParam<CCSPlayer_ItemServices>(0).Pawn.Value) is not { } player) return HookResult.Continue;
        if (_match.Level(Id(player), RandomCatalog.PistolMaster) == 0) return HookResult.Continue;
        var item = hook.GetParam<CEconItemView>(1);
        if (item.Handle == 0 || item.ItemDefinitionIndex == 0) return HookResult.Continue;
        var data = VirtualFunctions.GetCSWeaponDataFromKey(1, item.ItemDefinitionIndex.ToString(CultureInfo.InvariantCulture));
        if (!PrimaryWeapon(data)) return HookResult.Continue;
        hook.SetReturn(AcquireResult.NotAllowedByProhibition);
        return HookResult.Handled;
    }

    private HookResult OnRestrictedWeaponUse(DynamicHook hook)
    {
        if (!IsRunning || !_match.RoundOpen ||
            hook.GetParam<CCSPlayer_WeaponServices>(0).Pawn.Value is not { IsValid: true } pawn ||
            Controller(pawn) is not { } player) return HookResult.Continue;
        var item = hook.GetParam<CBasePlayerWeapon>(1);
        // The ground auto-pickup path may ask CanUse before it asks CanAcquire.
        // Do not block equipping or throwing a reward already in the backpack.
        if (item.IsValid && !item.OwnerEntity.IsValid && CaorenCupGrenadeSupply.Types.Contains(item.DesignerName) &&
            Participant(player) && player.PawnIsAlive && player.PlayerPawn.Value is { } pickupPawn)
        {
            var carried = CaorenCupGrenadeSupply.CarryCounts(pickupPawn, item.DesignerName);
            var limits = AcquisitionLimits(player, item.DesignerName);
            if (RandomGrenadeCapacity.ResolveAcquisition(AcquireResult.Allowed, carried, limits) != AcquireResult.Allowed)
            {
                hook.SetReturn(false);
                return HookResult.Handled;
            }
        }
        if (item.IsValid && OldEra(player) && CaorenCupDamageSources.IsGun(item.DesignerName))
        {
            hook.SetReturn(false);
            return HookResult.Handled;
        }
        if (!_blackHoles.ContainsKey(pawn.EntityHandle.Raw) &&
            (_match.Level(Id(player), RandomCatalog.PistolMaster) == 0 || !item.IsValid || !PrimaryWeapon(item.As<CCSWeaponBase>().VData)))
            return HookResult.Continue;
        hook.SetReturn(false);
        return HookResult.Handled;
    }

    private void PayForBloodGrenade(CCSPlayerController player)
    {
        var level = _match.Level(Id(player), RandomCatalog.BloodHe);
        if (level == 0 || player.PlayerPawn.Value is not { } pawn ||
            !_match.TryUse(Id(player), RandomCatalog.BloodHe, 3, 0, Server.CurrentTime)) return;
        var cost = RandomSecondBatchRules.BloodHe(level).Cost;
        pawn.Health = Math.Max(1, pawn.Health - cost);
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iHealth");
        _bloodThrows[pawn.EntityHandle.Raw] = (Server.CurrentTime, new(Id(player), pawn.EntityHandle.Raw, level));
    }

    private void BindBloodGrenade(CHEGrenadeProjectile he)
    {
        if (_bloodThrows.TryGetValue(he.Thrower.Raw, out var item) && Server.CurrentTime - item.When <= 0.25f)
        {
            _bloodThrows.Remove(he.Thrower.Raw);
            _bloodGrenades[he.EntityHandle.Raw] = item.Grenade;
        }
    }

    private void RecordBloodGrenadeDamage(CCSPlayerController owner, CTakeDamageInfo damage, int actual)
    {
        if (!_bloodGrenades.TryGetValue(damage.Inflictor.Raw, out var grenade) ||
            grenade.Owner != Id(owner) || !owner.PawnIsAlive || owner.PlayerPawn.Raw != grenade.Pawn ||
            _match.Level(grenade.Owner, RandomCatalog.BloodHe) == 0) return;
        var gain = grenade.Damage.Add(actual);
        if (gain > 0 && owner.PlayerPawn.Value is { Health: > 0 } pawn) Heal(pawn, gain, RandomCatalog.BloodHe);
    }

    private void ObserveKnifeSwing(CCSPlayerController player)
    {
        if (_match.Level(Id(player), RandomCatalog.KnifeAccel) == 0 ||
            (player.Buttons & (PlayerButtons.Attack | PlayerButtons.Attack2)) != PlayerButtons.Attack) return;
        var round = _match.RoundId;
        var tick = Server.TickCount;
        var handle = player.PlayerPawn.Raw;
        Server.NextFrame(() =>
        {
            if (!IsRunning || !_match.RoundOpen || _match.RoundId != round || !player.IsValid || !player.PawnIsAlive ||
                player.PlayerPawn.Raw != handle || _knifeContact.GetValueOrDefault(handle, int.MinValue) >= tick ||
                _match.Level(Id(player), RandomCatalog.KnifeAccel) == 0) return;
            var prior = _knifeBoost.GetValueOrDefault(handle);
            var now = Server.CurrentTime;
            var updated = (now + 3, now < prior.Until ? Math.Min(5, prior.Stacks + 1) : 1);
            _knifeBoost[handle] = updated;
            if (prior != updated) RecordCardFact(Id(player), RandomCatalog.KnifeAccel, "knifeBoosts");
        });
    }

    private int KnifeSpeedBonus(CCSPlayerController player, bool knife, double now)
    {
        var raw = player.PlayerPawn.Raw;
        if (!_knifeBoost.TryGetValue(raw, out var boost)) return 0;
        if (!knife || now >= boost.Until)
        {
            _knifeBoost.Remove(raw);
            return 0;
        }
        return boost.Stacks * RandomReferenceRules.Tier(_match.Level(Id(player), RandomCatalog.KnifeAccel), 30, 50, 80);
    }

    private float OpeningDamage(string id, bool outgoing) =>
        _openings.TryGetValue(id, out var state) && state.DealtFirst == outgoing && Server.CurrentTime < state.Until ? 0.50f : 0;

    private void RecordOpenings(CCSPlayerController attacker, CCSPlayerController victim)
    {
        var now = Server.CurrentTime;
        var source = Id(attacker);
        var target = Id(victim);
        _openings.TryAdd(source, new(true, now + 2));
        _openings.TryAdd(target, new(false, now + 5));
    }

    private void KnockUpAgain(CCSPlayerPawn target, CCSPlayerPawn source)
    {
        var handle = new CHandle<CCSPlayerPawn>(target.EntityHandle.Raw);
        var sourceHandle = new CHandle<CCSPlayerPawn>(source.EntityHandle.Raw);
        var visualRound = _visuals.Round;
        var round = _match.RoundId;
        // Apply after the engine's damage and tagging updates.
        Server.NextWorldUpdate(() =>
        {
            if (!IsRunning || !_match.RoundOpen || _match.RoundId != round ||
                handle.Value is not { IsValid: true, Health: > 0 } victim || victim.MoveType == MoveType_t.MOVETYPE_NONE ||
                sourceHandle.Value is not { IsValid: true } attacker || Controller(attacker) is not { } owner ||
                _match.Level(Id(owner), RandomCatalog.QuickScrape) == 0) return;
            if (!_knockups.TryGetValue(handle.Raw, out var window))
                _knockups[handle.Raw] = window = new();
            if (!window.Available(Server.CurrentTime)) return;
            var before = SnapshotReferencePosition(victim.AbsVelocity);
            if (CaorenCupPlayerMovement.Knockback(victim, attacker, 100, 165, 0.5f, 240, retainUpward: true) &&
                Distance(before, victim.AbsVelocity) > .01f)
            {
                window.Record(Server.CurrentTime);
                if (Capturing && Controller(victim) is { } who && PlayingHuman(who) && PlayingHuman(owner))
                {
                    _match.Combat(Id(who), "forced");
                    _match.Combat(Id(who), "forcedRoot");
                    ActorStats(Id(who)).ForcedUntil = Server.CurrentTime + 1;
                    _match.Combat(Id(owner), "controls", card: RandomCatalog.QuickScrape);
                }
                if (visualRound == _visuals.Round) PlayerPulse(victim, RandomCatalog.QuickScrape, "up");
            }
        });
    }

    private void TickSecondPassive(CCSPlayerController player, CCSPlayerPawn pawn, string id, float now)
    {
        if (_match.Level(id, RandomCatalog.PistolMaster) == 0 || pawn.WeaponServices is not { } weapons ||
            pawn.ItemServices?.As<CCSPlayer_ItemServices>() is not { } items) return;
        foreach (var handle in weapons.MyWeapons.ToArray())
            if (handle.Value is { IsValid: true } weapon && weapon.OwnerEntity.Raw == pawn.EntityHandle.Raw &&
                PrimaryWeapon(weapon.As<CCSWeaponBase>().VData))
                items.DropActivePlayerWeapon(weapon);
    }

    private static bool Pistol(CBasePlayerWeapon? weapon) => weapon is { IsValid: true } &&
        weapon.As<CCSWeaponBase>().VData is { Handle: not 0, GearSlot: gear_slot_t.GEAR_SLOT_PISTOL };

    private bool StartBlackHole(CCSPlayerController owner)
    {
        if (owner.PlayerPawn.Value is not { IsValid: true, MovementServices: not null } pawn ||
            pawn.MoveType != MoveType_t.MOVETYPE_WALK || pawn.IsDefusing ||
            (pawn.WeaponServices?.ActiveWeapon.Value is { DesignerName: "weapon_c4" } c4 && c4.As<CC4>().StartedArming))
            return false;
        var state = new BlackHoleState(pawn, owner.TeamNum, Server.CurrentTime + 40);
        _blackHoles.Add(pawn.EntityHandle.Raw, state);
        SetMoveType(pawn, MoveType_t.MOVETYPE_NONE, MoveType_t.MOVETYPE_NONE);
        pawn.Teleport(null, null, new Vector(0, 0, 0));
        SetBlackHolePose(pawn, true);
        UpdateVortex(owner, state);
        return true;
    }

    private void UpdateVortex(CCSPlayerController owner, BlackHoleState state) =>
        Status(VisualPlayer.From(owner), RandomCatalog.BlackHole, "vortex", state.Expires,
            value: state.Kills, critical: true, world: true);

    private static void SetBlackHolePose(CCSPlayerPawn pawn, bool duck)
    {
        var movement = pawn.MovementServices?.As<CCSPlayer_MovementServices>();
        if (movement is null) return;
        movement.DuckOverride = duck;
        if (duck) movement.DuckAmount = 1;
        Utilities.SetStateChanged(pawn, "CBasePlayerPawn", "m_pMovementServices");
    }

    private void TickBlackHoles()
    {
        if (_blackHoles.Count == 0) return;
        var now = Server.CurrentTime;
        var combatants = Utilities.GetPlayers().Where(player => Participant(player) && player.PawnIsAlive).ToArray();
        foreach (var (raw, state) in _blackHoles.ToArray())
        {
            if (!IsRunning || !_match.RoundOpen || state.Expires <= now ||
                state.Pawn.Value is not { IsValid: true, Health: > 0, AbsOrigin: { } center } pawn ||
                Controller(pawn) is not { } owner || owner.TeamNum != state.Side)
            { EndBlackHole(raw, state); continue; }
            if (pawn.WeaponServices?.As<CCSPlayer_WeaponServices>() is { } weapons && weapons.NextAttack < now + 0.10f)
            {
                weapons.NextAttack = now + 0.15f;
                Utilities.SetStateChanged(pawn, "CBasePlayerPawn", "m_pWeaponServices");
            }
            foreach (var player in combatants)
            {
                if (!_match.RoundOpen || !_blackHoles.ContainsKey(raw)) break;
                if (player.PlayerPawn.Value is not { IsValid: true, Health: > 0, AbsOrigin: { } at } target ||
                    target.EntityHandle.Raw == raw) continue;
                var dx = center.X - at.X;
                var dy = center.Y - at.Y;
                var length = MathF.Sqrt(dx * dx + dy * dy);
                var distance = Distance(center, at);
                var reach = Math.Clamp(pawn.Collision.Maxs.X + target.Collision.Maxs.X + 6, 16, 72);
                if (now >= state.LethalAt && distance <= reach && BlackHoleCanTouch(target, pawn))
                {
                    ExecuteBlackHoleTarget(owner, player, target);
                    if (!player.PawnIsAlive || target.Health <= 0)
                    {
                        state.Kills++;
                        if (_blackHoles.ContainsKey(raw)) UpdateVortex(owner, state);
                    }
                    continue;
                }
                if (length < 0.01f || target.MoveType == MoveType_t.MOVETYPE_NONE) continue;
                var speed = RandomSecondBatchRules.PullSpeed(distance, state.Kills);
                var vel = target.AbsVelocity;
                var toward = (vel.X * dx + vel.Y * dy) / length;
                var add = Math.Clamp((speed - toward) * 0.08f, 0, speed * 0.18f);
                if (add > 0) target.Teleport(null, null, new Vector(vel.X + dx / length * add, vel.Y + dy / length * add, vel.Z));
            }
        }
    }

    private static bool BlackHoleCanTouch(CCSPlayerPawn from, CCSPlayerPawn to)
    {
        var a = from.AbsOrigin!;
        var b = to.AbsOrigin!;
        var trace = Trace.TraceEndShape(new(a.X, a.Y, a.Z + 24), new(b.X, b.Y, b.Z + 24), from);
        return !trace.IsAllSolid && (trace.Fraction >= 0.98f || trace.HitEntity()?.EntityHandle.Raw == to.EntityHandle.Raw);
    }

    private void ExecuteBlackHoleTarget(CCSPlayerController owner, CCSPlayerController target, CCSPlayerPawn pawn)
    {
        var raw = pawn.EntityHandle.Raw;
        _blackHoleExecutions.Add(raw);
        try
        {
            if (Enemy(owner, target)) DealBuffDamage(owner, pawn, 100_000, card: RandomCatalog.BlackHole);
            if (target.PawnIsAlive && pawn.Health > 0) target.CommitSuicide(false, true);
            if (!target.PawnIsAlive || pawn.Health <= 0) CreditHoleAlly(owner, target);
        }
        finally { _blackHoleExecutions.Remove(raw); }
    }

    private void EndBlackHole(uint raw, BlackHoleState state)
    {
        _blackHoles.Remove(raw);
        _visuals.End(raw, RandomCatalog.BlackHole);
        if (state.Pawn.Value is not { IsValid: true, Health: > 0 } pawn) return;
        if (pawn.MoveType == MoveType_t.MOVETYPE_NONE) SetMoveType(pawn, state.MoveType, state.ActualMoveType);
        SetBlackHolePose(pawn, state.DuckOverride);
    }

    private void ResetSecondBatchState()
    {
        foreach (var (raw, state) in _blackHoles.ToArray()) EndBlackHole(raw, state);
        _openings.Clear();
        _bloodThrows.Clear();
        _bloodGrenades.Clear();
        _knifeContact.Clear();
        _knifeBoost.Clear();
        ResetSecondBatchVision();
    }
}
