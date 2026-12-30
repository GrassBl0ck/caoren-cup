using CaotaiCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Events;
using CounterStrikeSharp.API.Modules.Memory;
using CounterStrikeSharp.API.Modules.Memory.DynamicFunctions;
using CounterStrikeSharp.API.Modules.Utils;
using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;

namespace Caoren.AbilityMode;

public sealed partial class CounterStrikeAbilityRuntimeAdapter
{
    private readonly Dictionary<string, (string Life, int Tick)> _candidateEnvironmentHits = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Life, string Caster)> _candidateSnowScoreCredits = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _candidatePoisonMovement = new(StringComparer.Ordinal);
    private nint _activeCandidateDamage;
    private uint _activeCandidateVictim;
    private string? _activeCandidateCaster;
    private bool _utilityAcquireHooked;

    private static string? ClassifyCandidateDamageSource(AbilitySeatState? attacker, CTakeDamageInfo damage)
    {
        if (attacker?.AbilityId is not ("utility_specialist" or "witch")) return null;
        var inflictor = damage.Inflictor.Value;
        if (inflictor?.DesignerName is "hegrenade_projectile" or "inferno" or "molotov_projectile" or "incgrenade_projectile")
            return inflictor.DesignerName;
        return null;
    }

    private void ObserveCandidateDamage(CCSPlayerController victim, AbilitySeatState target, CCSPlayerController? attacker,
        AbilitySeatState? source, RoleDamageKind kind, CTakeDamageInfo damage)
    {
        if (!_roleRegistry.IsEnabled("snow_golem") || !IsCurrentRoundOngoing(Controller.Runtime.State)) return;
        if (target.CurrentLifeKey is { } life && damage.Damage > 0)
        {
            var inflictor = damage.Inflictor.Value?.DesignerName;
            var world = (damage.BitsDamageType & DamageTypes_t.DMG_FALL) != 0
                || (attacker is null && inflictor is ("worldspawn" or "trigger_hurt" or "func_door" or "func_movelinear"));
            if (world) _candidateEnvironmentHits[target.SeatId] = (life, Server.TickCount);
            else _candidateEnvironmentHits.Remove(target.SeatId);
        }
        if (source?.AbilityId != "snow_golem" || kind != RoleDamageKind.Firearm
            || victim.PlayerPawn.Value?.AbsOrigin is not { } end || attacker?.PlayerPawn.Value?.AbsOrigin is not { } start) return;
        _roles.SnowGolem.QueueHit(Server.TickCount, source, target, new Vector2(end.X - start.X, end.Y - start.Y),
            damage.Damage, HasRewindProtection(target));
    }

    private HookResult OnAbilityCandidateDeath(EventPlayerDeath @event, GameEventInfo info)
    {
        if (!IsCurrentRoundOngoing(Controller.Runtime.State) || !TryParticipant(@event.Userid, out var victim)
            || FindSeat(victim!) is not { } target) return HookResult.Continue;
        if (@event.Attacker is { IsValid: true } recorded && recorded.EntityHandle.Raw != victim!.EntityHandle.Raw)
            return HookResult.Continue;
        if (GetCandidateDeathSeat(victim!, target) is { } seat && ResolveCandidatePlayer(seat) is { } owner)
        {
            @event.Attacker = owner;
            if (seat.AbilityId == "snow_golem" && target.CurrentLifeKey is { } life)
                _candidateSnowScoreCredits[target.SeatId] = (life, seat.SeatId);
        }
        return HookResult.Continue;
    }

    private void SettleCandidateSnowScore(AbilitySeatState victim, string life, AbilitySeatState? killer,
        CCSPlayerController? attacker, bool counted)
    {
        if (!_candidateSnowScoreCredits.Remove(victim.SeatId, out var credit) || !counted
            || credit.Life != life || credit.Caster != killer?.SeatId || attacker is not { IsValid: true }
            || attacker.ActionTrackingServices?.MatchStats is not { } scoreboard) return;

        // The engine records the environment death before emitting the event.
        // Its rewritten attacker feeds the kill feed and web stats, but not the engine scoreboard.
        scoreboard.Kills++;
        Utilities.SetStateChanged(attacker, "CCSPlayerController", "m_pActionTrackingServices");
    }

    private AbilitySeatState? GetCandidateDeathSeat(CCSPlayerController victim, AbilitySeatState target)
    {
        string? sourceSeat = IsCandidateDamageVictim(victim) ? _activeCandidateCaster : null;
        if (sourceSeat is null && _roleRegistry.IsEnabled("snow_golem")
            && _candidateEnvironmentHits.TryGetValue(target.SeatId, out var environment)
            && environment.Life == target.CurrentLifeKey && Server.TickCount - environment.Tick is >= 0 and <= 1)
        {
            sourceSeat = _roles.SnowGolem.EnvironmentKillOwner(target.CurrentLifeKey, DateTimeOffset.UtcNow, wasEnvironmentDamage: true);
        }
        return FindSeat(sourceSeat);
    }

    private bool IsCandidateDamageVictim(CCSPlayerController victim) =>
        _activeCandidateDamage != 0 && victim.PlayerPawn.Raw == _activeCandidateVictim;

    private CCSPlayerController? ResolveCandidatePlayer(AbilitySeatState seat) =>
        Utilities.GetPlayers().FirstOrDefault(player => TryParticipant(player, out _) && AbilityIdentity.KeyFor(player) == seat.CurrentSteamId);

    private void TickCandidateRoles()
    {
        var snow = _roleRegistry.IsEnabled("snow_golem");
        var witch = _roleRegistry.IsEnabled("witch");
        if ((!snow && !witch) || !IsCurrentRoundOngoing(Controller.Runtime.State)) return;
        var now = DateTimeOffset.UtcNow;
        if (snow)
        {
            _roles.SnowGolem.ApplyPending(Server.TickCount, now, hit =>
            {
                var seat = FindSeat(hit.TargetSeatId);
                if (seat is null || seat.CurrentLifeKey != hit.LifeKey || HasRewindProtection(seat)
                    || ResolveCandidatePlayer(seat) is not { PawnIsAlive: true } player
                    || player.PlayerPawn.Value is not { IsValid: true } pawn) return false;
                pawn.Teleport(null, null, ToEngineVector(FromEngineVector(pawn.AbsVelocity) + hit.Impulse));
                return true;
            });
        }
        if (!witch) return;
        foreach (var target in _roles.Players.ToArray())
        {
            var seat = target.Seat;
            if (!seat.IsAlive) continue;
            var multiplier = _roles.Witch.GetMovementMultiplier(seat, now);
            var pulses = _roles.Witch.TakeDueTicks(seat, now);
            if (pulses.Count == 0 && _candidatePoisonMovement.GetValueOrDefault(seat.SeatId, 1) == multiplier) continue;
            var player = ResolveCandidatePlayer(seat);
            if (player is not { PawnIsAlive: true } || player.PlayerPawn.Value is not { IsValid: true } pawn) continue;
            UpdatePoisonMovement(player, seat, multiplier);
            foreach (var pulse in pulses)
            {
                if (!player.PawnIsAlive) break;
                if (FindSeat(pulse.CasterSeatId) is { AbilityId: "witch" } caster)
                    DealWitchDamage(caster, player, pawn, seat, pulse.Damage, isTrueDamage: false);
            }
        }
    }

    private void ClearCandidateRoundState()
    {
        _candidateEnvironmentHits.Clear();
        _candidateSnowScoreCredits.Clear();
        _candidatePoisonMovement.Clear();
    }

    private void UpdatePoisonMovement(CCSPlayerController player, AbilitySeatState seat, double multiplier)
    {
        if (multiplier >= 1)
        {
            _candidatePoisonMovement.Remove(seat.SeatId);
            Controller.Movement.Remove(seat.SeatId, WitchRoleHandler.MovementSource);
        }
        else
        {
            _candidatePoisonMovement[seat.SeatId] = multiplier;
            Controller.Movement.Set(seat.SeatId, WitchRoleHandler.MovementSource, multiplier);
        }
        ApplyMovement(player, seat);
    }

    private AbilityEffectResult ApplyWitchUltimate(AbilitySeatState casterSeat, int charge)
    {
        var check = _roles.Witch.CanActivate(casterSeat, charge);
        if (!check.Ok) return check;
        if (!IsCurrentRoundOngoing(Controller.Runtime.State) || ResolveCandidatePlayer(casterSeat) is not { PawnIsAlive: true } caster
            || caster.PlayerPawn.Value is not { IsValid: true, AbsOrigin: { } origin } pawn)
            return AbilityEffectResult.Failed("CASTER_NOT_BOUND", "女巫当前无法使用主动技能。");
        SynchronizeAllOnlineRolePlayers();
        if (_roles.GetPlayer(casterSeat.SeatId) is not { } casterRole)
            return AbilityEffectResult.Failed("CASTER_NOT_BOUND", "女巫当前没有有效比赛席位。");
        var now = DateTimeOffset.UtcNow;
        var from = FromEngineVector(origin) + new Vector3(0, 0, 36);
        var targets = _roles.Witch.PlanUltimate(casterRole, _roles.Players, now, target =>
        {
            if (ResolveCandidatePlayer(target.Seat)?.PlayerPawn.Value is not { IsValid: true } enemy) return false;
            var line = Trace.TraceEndShape(ToEngineVector(from), ToEngineVector(target.Position + new Vector3(0, 0, 36)), pawn);
            return !line.IsAllSolid && (!line.DidHit() || line.HitEntity()?.EntityHandle.Raw == enemy.EntityHandle.Raw);
        });
        foreach (var target in targets)
        {
            if (ResolveCandidatePlayer(target.Target) is not { PawnIsAlive: true } enemy
                || enemy.PlayerPawn.Value is not { IsValid: true } enemyPawn) continue;
            DealWitchDamage(casterSeat, enemy, enemyPawn, target.Target, target.Damage, isTrueDamage: true);
            if (enemy.PawnIsAlive && _roles.Witch.Deepen(casterSeat, target.Target, now))
                UpdatePoisonMovement(enemy, target.Target, _roles.Witch.GetMovementMultiplier(target.Target, now));
        }
        return AbilityEffectResult.Succeeded(emptyCast: targets.Count == 0);
    }

    private void DealWitchDamage(AbilitySeatState caster, CCSPlayerController victim, CCSPlayerPawn pawn,
        AbilitySeatState target, int damage, bool isTrueDamage)
    {
        if (damage <= 0 || HasRewindProtection(target)) return;
        var scaled = (int)Math.Round(damage * _roles.GetIncomingDamageMultiplier(target, isTrueDamage,
            RoleDamageKind.DamageOverTime, 0, airborne: IsAbilityAirborne(pawn)), MidpointRounding.AwayFromZero);
        if (_roles.GetPlayer(target.SeatId) is { TemporaryHealth: > 0 } absorb)
            scaled = _roles.Balance.AbsorbDamage(absorb, scaled, isTrueDamage).RemainingLifeDamage;
        if (scaled <= 0) return;

        // Keep the engine's hit/death event and attacker attribution without applying armor
        // or running the role pipeline a second time for this already-calculated damage.
        var infoSize = Schema.GetClassSize("CTakeDamageInfo");
        var resultSize = Schema.GetClassSize("CTakeDamageResult");
        var infoMemory = Marshal.AllocHGlobal(infoSize);
        var resultMemory = Marshal.AllocHGlobal(resultSize);
        var previous = (_activeCandidateDamage, _activeCandidateVictim, _activeCandidateCaster);
        var armor = pawn.ArmorValue;
        var pawnHandle = pawn.EntityHandle.Raw;
        try
        {
            Marshal.Copy(new byte[infoSize], 0, infoMemory, infoSize);
            Marshal.Copy(new byte[resultSize], 0, resultMemory, resultSize);
            var input = new CTakeDamageInfo(infoMemory);
            var result = new CTakeDamageResult(resultMemory);
            if (ResolveCandidatePlayer(caster) is { } attacker)
            {
                var source = attacker.PlayerPawn.Value is { IsValid: true } ? attacker.PlayerPawn.Raw : attacker.EntityHandle.Raw;
                input.Attacker.Raw = source;
                input.Inflictor.Raw = source;
            }
            input.Damage = scaled;
            input.BitsDamageType = DamageTypes_t.DMG_GENERIC;
            Schema.SetSchemaValue(resultMemory, "CTakeDamageResult", "m_pOriginatingInfo", infoMemory);
            result.HealthBefore = pawn.Health;
            result.HealthLost = result.TotalledHealthLost = Math.Min(pawn.Health, scaled);
            result.DamageDealt = result.PreModifiedDamage = result.TotalledDamageDealt = scaled;
            (_activeCandidateDamage, _activeCandidateVictim, _activeCandidateCaster) = (infoMemory, pawnHandle, caster.SeatId);
            if (armor > 0) pawn.ArmorValue = 0;
            VirtualFunctions.CBaseEntity_TakeDamageOld(pawn, input, result);
        }
        finally
        {
            (_activeCandidateDamage, _activeCandidateVictim, _activeCandidateCaster) = previous;
            Marshal.FreeHGlobal(resultMemory);
            Marshal.FreeHGlobal(infoMemory);
            if (armor > 0 && pawn.IsValid && victim.IsValid && victim.PawnIsAlive && victim.PlayerPawn.Raw == pawnHandle)
            {
                pawn.ArmorValue = armor;
                Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_ArmorValue");
            }
        }
        // The separate candidate hurt hook does not update this projection. Otherwise the
        // ultimate's normal ApplyAllRolePlayers call overwrites the new native health.
        if (victim.IsValid) SynchronizeRolePlayer(victim, target, restoreLedgerOnReconnect: false);
    }

    private HookResult OnUtilityGrenadeThrown(EventGrenadeThrown @event, GameEventInfo info)
    {
        var state = Controller.Runtime.State;
        if (!IsCurrentRoundOngoing(state) || !TryParticipant(@event.Userid, out var player)
            || FindSeat(player!) is not { AbilityId: "utility_specialist", CurrentLifeKey: { } life } seat
            || string.IsNullOrWhiteSpace(@event.Weapon)) return HookResult.Continue;
        var weapon = @event.Weapon.StartsWith("weapon_", StringComparison.Ordinal) ? @event.Weapon : "weapon_" + @event.Weapon;
        var throwId = $"{life}:{Server.TickCount}:{weapon}";
        if (!_roles.UtilitySpecialist.TryBookRefund(seat, throwId, weapon, DateTimeOffset.UtcNow)) return HookResult.Continue;
        var generation = _callbackGeneration;
        var round = state!.CurrentRoundKey;
        _plugin.AddTimer(0.1f, () =>
        {
            if (generation != _callbackGeneration || Controller.Runtime.State is not { } current || current != state
                || current.CurrentRoundKey != round || !IsCurrentRoundOngoing(current) || seat.CurrentLifeKey != life
                || ResolveCandidatePlayer(seat) is not { PawnIsAlive: true } thrower) return;
            if (thrower.PlayerPawn.Value is { IsValid: true } pawn && HasUtilityGrenadeCapacity(seat, pawn, weapon))
                thrower.GiveNamedItem(weapon);
        });
        return HookResult.Continue;
    }

    private HookResult OnUtilityPlayerBlind(EventPlayerBlind @event, GameEventInfo info)
    {
        if (!_roleRegistry.IsEnabled("utility_specialist") || !IsCurrentRoundOngoing(Controller.Runtime.State)
            || !TryParticipant(@event.Attacker, out var attacker) || !TryParticipant(@event.Userid, out var target)
            || FindSeat(attacker!) is not { AbilityId: "utility_specialist" } caster || FindSeat(target!) is not { } victim)
            return HookResult.Continue;
        if (_roles.UtilitySpecialist.ObserveEnemyFlash(caster, victim, @event.BlindDuration, DateTimeOffset.UtcNow))
            Controller.ScheduleCurrent();
        return HookResult.Continue;
    }

    private void RegisterUtilityAcquireHook()
    {
        if (!_roleRegistry.IsEnabled("utility_specialist")) return;
        try
        {
            VirtualFunctions.CCSPlayer_ItemServices_CanAcquireFunc.Hook(OnAbilityCanAcquire, HookMode.Post);
            _utilityAcquireHooked = true;
        }
        catch (Exception ex)
        {
            _plugin.Logger.LogWarning(ex, "无法挂接道具手携带上限；保留原生获取限制。");
        }
    }

    private void UnregisterUtilityAcquireHook()
    {
        if (!_utilityAcquireHooked) return;
        VirtualFunctions.CCSPlayer_ItemServices_CanAcquireFunc.Unhook(OnAbilityCanAcquire, HookMode.Post);
        _utilityAcquireHooked = false;
    }

    private HookResult OnAbilityCanAcquire(DynamicHook hook)
    {
        if (!IsCurrentRoundOngoing(Controller.Runtime.State)
            || hook.GetReturn<AcquireResult>() is not (AcquireResult.ReachedGrenadeTypeLimit or AcquireResult.ReachedGrenadeTotalLimit))
            return HookResult.Continue;
        var itemServices = hook.GetParam<CCSPlayer_ItemServices>(0);
        var pawn = itemServices.Pawn.Value?.As<CCSPlayerPawn>();
        if (pawn is not { IsValid: true } || pawn.Controller.Value?.As<CCSPlayerController>() is not { IsValid: true } player
            || FindSeat(player) is not { AbilityId: "utility_specialist" } seat) return HookResult.Continue;
        var itemId = hook.GetParam<CEconItemView>(1).ItemDefinitionIndex;
        var weapon = itemId switch
        {
            43 => "weapon_flashbang", 44 => "weapon_hegrenade", 45 => "weapon_smokegrenade",
            46 => "weapon_molotov", 47 => "weapon_decoy", 48 => "weapon_incgrenade", _ => null,
        };
        if (weapon is null || !HasUtilityGrenadeCapacity(seat, pawn, weapon)) return HookResult.Continue;
        hook.SetReturn(AcquireResult.Allowed);
        return HookResult.Handled;
    }

    private bool HasUtilityGrenadeCapacity(AbilitySeatState seat, CCSPlayerPawn pawn, string weapon)
    {
        var inventory = CaotaiCupGrenadeSupply.Inventory(pawn);
        var flash = weapon == "weapon_flashbang";
        var typeLimit = ConVar<int>.Find(flash ? "ammo_grenade_limit_flashbang" : "ammo_grenade_limit_default")
            ?.Value ?? (flash ? 2 : 1);
        var totalLimit = ConVar<int>.Find("ammo_grenade_limit_total")?.Value ?? 4;
        return _roles.UtilitySpecialist.CanCarryGrenade(seat, inventory.GetValueOrDefault(weapon), inventory.Values.Sum(), typeLimit, totalLimit);
    }
}
