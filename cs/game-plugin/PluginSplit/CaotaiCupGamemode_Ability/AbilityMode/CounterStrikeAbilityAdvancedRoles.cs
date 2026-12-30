using CaotaiCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Utils;
using System.Numerics;
using Vector = CounterStrikeSharp.API.Modules.Utils.Vector;

namespace Caoren.AbilityMode;

public sealed partial class CounterStrikeAbilityRuntimeAdapter
{
    private static bool IsCurrentRoundOngoing(AbilityMatchState? state) =>
        state?.Lifecycle == AbilityRuntimeLifecycle.Running && state.CurrentRoundKey is { } key
        && !state.SettledRounds.Contains(key);

    private static bool IsAbilityAirborne(CCSPlayerPawn pawn) =>
        pawn.MoveType == MoveType_t.MOVETYPE_WALK && pawn.WaterLevel == 0
        && (pawn.Flags & (uint)PlayerFlags.FL_ONGROUND) == 0;

    private void ObserveAssassinMovement(AbilitySeatState seat, CCSPlayerPawn pawn)
    {
        var velocity = pawn.AbsVelocity;
        _roles.Assassin.ObserveMovement(seat, DateTimeOffset.UtcNow, pawn.MoveType == MoveType_t.MOVETYPE_WALK
            && pawn.WaterLevel == 0 && (pawn.Flags & (uint)PlayerFlags.FL_ONGROUND) != 0,
            Math.Sqrt(velocity.X * velocity.X + velocity.Y * velocity.Y));
    }

    private void OnAbilityCheckTransmit(CCheckTransmitInfoList infoList)
    {
        if (!_roleRegistry.IsEnabled("assassin") || !IsCurrentRoundOngoing(Controller.Runtime.State)) return;
        var now = DateTimeOffset.UtcNow;
        var hidden = new List<(byte Team, CCSPlayerPawn Pawn, CBasePlayerWeapon[] Weapons)>();
        foreach (var player in Utilities.GetPlayers())
        {
            if (!TryParticipant(player, out _) || !player.PawnIsAlive || FindSeat(player) is not { AbilityId: "assassin" } seat
                || !_roles.Assassin.IsHidden(seat, now) || player.PlayerPawn.Value is not { IsValid: true } pawn) continue;
            var weapons = pawn.WeaponServices?.MyWeapons.Select(handle => handle.Value)
                .OfType<CBasePlayerWeapon>().Where(weapon => weapon.IsValid && weapon.OwnerEntity.Raw == pawn.EntityHandle.Raw).ToArray() ?? [];
            hidden.Add((player.TeamNum, pawn, weapons));
        }
        if (hidden.Count == 0) return;
        foreach (var (info, observer) in infoList)
        {
            if (observer is not { IsValid: true, IsHLTV: false } || observer.TeamNum < 2) continue;
            foreach (var (team, pawn, weapons) in hidden)
            {
                if (team == observer.TeamNum) continue;
                info.TransmitEntities.Remove(pawn);
                foreach (var weapon in weapons) info.TransmitEntities.Remove(weapon);
            }
        }
    }

    private void OnAbilityButtonsChanged(CCSPlayerController player, PlayerButtons pressed, PlayerButtons released)
    {
        if ((pressed & PlayerButtons.Jump) == 0 || !IsCurrentRoundOngoing(Controller.Runtime.State)
            || !TryParticipant(player, out _) || !player.PawnIsAlive
            || FindSeat(player) is not { AbilityId: "sky_courier" }
            || player.PlayerPawn.Value is not { IsValid: true } pawn || !IsAbilityAirborne(pawn))
            return;
        if (ConVar<float>.Find("sv_jump_impulse")?.Value is not { } impulse
            || !float.IsFinite(impulse) || impulse <= 0) return;
        var velocity = pawn.AbsVelocity;
        pawn.Teleport(null, null, new Vector(velocity.X, velocity.Y, impulse));
    }

    private static Vector ToEngineVector(Vector3 value) => new(value.X, value.Y, value.Z);
    private static Vector3 FromEngineVector(Vector value) => new(value.X, value.Y, value.Z);

    private static Vector3? VerifyAbilityLanding(CCSPlayerPawn pawn, Vector3 desired, Vector3 candidate)
    {
        var groundStart = candidate + new Vector3(0, 0, 10);
        var groundEnd = candidate - new Vector3(0, 0, 32);
        var ground = Trace.TraceHullShape(ToEngineVector(groundStart), ToEngineVector(groundEnd),
            new(-15, -15, 0), new(15, 15, 2), pawn);
        if (!ground.DidHit() || ground.IsAllSolid || ground.Fraction is <= 0 or >= 1 || ground.Normal.Z < 0.7f)
            return null;
        var feet = Vector3.Lerp(groundStart, groundEnd, ground.Fraction) + new Vector3(0, 0, 1);

        // Check the standing hull even when the player is crouched or in the air.
        var room = Trace.TraceHullShape(ToEngineVector(feet), ToEngineVector(feet + new Vector3(0, 0, 0.5f)),
            new(-16, -16, 0), new(16, 16, 72), pawn);
        if (room.IsAllSolid || room.DidHit() || room.Fraction < 1) return null;
        if (candidate != desired)
        {
            var route = Trace.TraceEndShape(ToEngineVector(desired + new Vector3(0, 0, 8)),
                ToEngineVector(feet + new Vector3(0, 0, 8)), pawn);
            if (route.IsAllSolid || route.DidHit()) return null;
        }
        var occupied = Utilities.GetPlayers().Any(player =>
        {
            if (!player.IsValid || !player.PawnIsAlive || player.PlayerPawn.Value is not { IsValid: true } other
                || other.EntityHandle.Raw == pawn.EntityHandle.Raw || other.AbsOrigin is not { } position) return false;
            var difference = FromEngineVector(position) - feet;
            return Math.Abs(difference.X) < 32 && Math.Abs(difference.Y) < 32 && Math.Abs(difference.Z) < 72;
        });
        return occupied ? null : feet;
    }

    private static bool HasRewindProtection(AbilitySeatState seat) =>
        seat.RecoverableUntil.TryGetValue(AbilityRewindRules.ProtectionKey, out var until) && until > DateTimeOffset.UtcNow;

    private void ApplyGlassCannonExplosion(CCSPlayerController player, AbilitySeatState seat)
    {
        if (player.PlayerPawn.Value is not { IsValid: true, AbsOrigin: { } position } source) return;
        SynchronizeAllOnlineRolePlayers();
        var origin = FromEngineVector(position);
        var targets = Utilities.GetPlayers().Where(candidate => candidate is { IsValid: true, PawnIsAlive: true })
            .Select(candidate => (Seat: FindSeat(candidate), Pawn: candidate.PlayerPawn.Value))
            .Where(candidate => candidate.Seat is not null && candidate.Pawn is { IsValid: true })
            .GroupBy(candidate => candidate.Seat!.SeatId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Pawn!, StringComparer.Ordinal);
        var hits = _roles.GlassCannon.OnFormalDeath(seat, origin, _roles.Players, target =>
        {
            if (HasRewindProtection(target.Seat) || !targets.TryGetValue(target.Seat.SeatId, out var pawn)) return false;
            var line = Trace.TraceEndShape(ToEngineVector(origin + new Vector3(0, 0, 36)),
                ToEngineVector(target.Position + new Vector3(0, 0, 36)), source);
            return !line.IsAllSolid && (!line.DidHit() || line.HitEntity()?.EntityHandle.Raw == pawn.EntityHandle.Raw);
        });
        foreach (var hit in hits)
        {
            if (!targets.TryGetValue(hit.Target.Seat.SeatId, out var targetPawn) || !targetPawn.IsValid || targetPawn.Health <= 0)
                continue;
            var before = targetPawn.Health;
            var after = _roles.ApplyGlassCannonHit(hit, before);
            if (after != before)
            {
                targetPawn.Health = after;
                Utilities.SetStateChanged(targetPawn, "CBaseEntity", "m_iHealth");
            }
        }
        if (hits.Count > 0) Controller.ScheduleCurrent();
    }
}
