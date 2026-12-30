using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using System.Numerics;

namespace Caoren.AbilityMode;

public sealed partial class CounterStrikeAbilityRuntimeAdapter
{
    private readonly Dictionary<string, RecoilSample> _berserkerRecoil = new(StringComparer.Ordinal);

    private readonly record struct RecoilIdentity(AbilitySeatState Seat, string Round, string? Life, uint Pawn, uint Weapon, int Generation);
    private readonly record struct RecoilFrame(Vector3 Angle, Vector3 Velocity, Vector3 View);

    private sealed class RecoilSample(RecoilIdentity identity, RecoilFrame frame)
    {
        public RecoilIdentity Identity { get; } = identity;
        public RecoilFrame Frame { get; set; } = frame;
        public bool Pending { get; set; }
    }

    private RecoilIdentity? ResolveRecoilIdentity(CCSPlayerPawn pawn, CBasePlayerWeapon weapon, AbilitySeatState seat)
    {
        var state = Controller.Runtime.State;
        return _roles.Berserker.IsUltimateActive(seat) && IsCurrentRoundOngoing(state) && state?.CurrentRoundKey is { } round
            ? new(seat, round, seat.CurrentLifeKey, pawn.EntityHandle.Raw, weapon.EntityHandle.Raw, _callbackGeneration)
            : null;
    }

    private void ObserveBerserkerRecoil(CCSPlayerPawn pawn, AbilitySeatState seat)
    {
        if (pawn.WeaponServices?.ActiveWeapon.Value is not { IsValid: true } weapon
            || ResolveRecoilIdentity(pawn, weapon, seat) is not { } identity) return;
        var sameSample = _berserkerRecoil.TryGetValue(seat.SeatId, out var sample) && sample.Identity == identity;
        if (sameSample && sample!.Pending) return;
        if (ReadBerserkerRecoil(pawn) is not { } observed) return;
        if (sameSample) sample!.Frame = observed.Frame;
        else _berserkerRecoil[seat.SeatId] = new(identity, observed.Frame);
    }

    private void QueueBerserkerShot(CCSPlayerController player, CCSPlayerPawn pawn, CBasePlayerWeapon weapon, AbilitySeatState seat)
    {
        if (ResolveRecoilIdentity(pawn, weapon, seat) is not { } identity) return;
        var shotTick = Server.TickCount;
        var clip = weapon.Clip1;
        var rate = _roles.Berserker.GetFireRateMultiplier(seat);
        if (!_berserkerRecoil.TryGetValue(seat.SeatId, out var sample) || sample.Identity != identity || sample.Pending)
            sample = null;
        else
            sample.Pending = true;

        // weapon_fire runs before the engine deducts ammo and sets the new attack tick.
        // A missing aim-punch sample must not cancel the magazine and speed bonuses.
        Server.NextFrame(() =>
        {
            if (sample is not null) sample.Pending = false;
            if (player is not { IsValid: true, PawnIsAlive: true, PlayerPawn.Value: { IsValid: true } livePawn }
                || !ReferenceEquals(FindSeat(player), seat)
                || livePawn.WeaponServices?.ActiveWeapon.Value is not { IsValid: true } liveWeapon
                || ResolveRecoilIdentity(livePawn, liveWeapon, seat) != identity) return;

            if (clip > 0 && liveWeapon.Clip1 == clip - 1
                && _roles.Berserker.ShouldPreserveAmmo(seat, WeaponUseKind.MagazineFirearm))
            {
                liveWeapon.Clip1 = clip;
                Utilities.SetStateChanged(liveWeapon, "CBasePlayerWeapon", "m_iClip1");
            }
            var next = CounterStrikeRoleAdapterRules.ScaleFireDelay(shotTick, liveWeapon.NextPrimaryAttackTick, rate);
            if (next != liveWeapon.NextPrimaryAttackTick && next > Server.TickCount)
            {
                liveWeapon.NextPrimaryAttackTick = next;
                Utilities.SetStateChanged(liveWeapon, "CBasePlayerWeapon", "m_nNextPrimaryAttackTick");
            }
            if (sample is null
                || !_berserkerRecoil.TryGetValue(seat.SeatId, out var current) || !ReferenceEquals(current, sample)
                || ReadBerserkerRecoil(livePawn) is not { } observed) return;

            var before = sample.Frame;
            var multiplier = (float)_roles.Berserker.GetPerShotRecoilMultiplier(seat);
            var adjusted = new RecoilFrame(
                BerserkerRoleHandler.ScaleShotRecoil(before.Angle, observed.Frame.Angle, multiplier),
                BerserkerRoleHandler.ScaleShotRecoil(before.Velocity, observed.Frame.Velocity, multiplier),
                BerserkerRoleHandler.ScaleShotRecoil(before.View, observed.Frame.View, multiplier));
            if (adjusted == observed.Frame) return;
            SetRecoilAngle(observed.Service.PredictableBaseAngle, adjusted.Angle);
            SetRecoilAngle(observed.Service.PredictableBaseAngleVel, adjusted.Velocity);
            SetRecoilAngle(observed.Service.UnpredictableBaseAngle, adjusted.View);
            sample.Frame = adjusted;
            Utilities.SetStateChanged(livePawn, "CCSPlayerPawn", "m_pAimPunchServices");
        });
    }

    private static (CCSPlayer_AimPunchServices Service, RecoilFrame Frame)? ReadBerserkerRecoil(CCSPlayerPawn pawn)
    {
        if (pawn.AimPunchServices is not { } service || service.Handle == IntPtr.Zero) return null;
        var frame = new RecoilFrame(ToVector(service.PredictableBaseAngle), ToVector(service.PredictableBaseAngleVel),
            ToVector(service.UnpredictableBaseAngle));
        return float.IsFinite(frame.Angle.LengthSquared()) && float.IsFinite(frame.Velocity.LengthSquared())
            && float.IsFinite(frame.View.LengthSquared()) ? (service, frame) : null;

        static Vector3 ToVector(QAngle angle) => new(angle.X, angle.Y, angle.Z);
    }

    private static void SetRecoilAngle(QAngle destination, Vector3 value)
    {
        destination.X = value.X;
        destination.Y = value.Y;
        destination.Z = value.Z;
    }
}
