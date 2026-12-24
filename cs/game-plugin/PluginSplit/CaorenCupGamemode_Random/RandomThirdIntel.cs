using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Microsoft.Extensions.Logging;

namespace CaorenCup.Gamemodes.Random;

public sealed partial class CaorenCupRandomPlugin
{
    private sealed record Pearl(string Owner, uint Pawn, int Round, float Thrown);
    private readonly Dictionary<uint, Pearl> _pearlThrows = new();
    private readonly Dictionary<int, (uint Handle, Pearl Cast)> _pearls = new();
    private readonly Dictionary<string, (string Target, uint Pawn, float Until)> _tigaWhite = new(StringComparer.Ordinal);
    private readonly HashSet<string> _tigaUsed = new(StringComparer.Ordinal);
    private float _thirdIntelTick;
    private bool _pearlNavUnavailable;

    public bool IsTigaWhite(CCSPlayerController viewer) => IsRunning && _match.RoundOpen && viewer.PawnIsAlive &&
        _tigaWhite.Values.Any(white => white.Pawn == viewer.PlayerPawn.Raw && white.Target == Id(viewer) &&
            Server.CurrentTime < white.Until);

    private void TickThirdIntel(CCSPlayerController[] live, float now)
    {
        if (now < _thirdIntelTick) return;
        _thirdIntelTick = now + 0.10f;
        foreach (var (id, effect) in _tigaWhite.ToArray())
            if (effect.Until <= now) _tigaWhite.Remove(id);
        foreach (var (key, pearl) in _pearls.ToArray())
            if (now - pearl.Cast.Thrown > 15) _pearls.Remove(key);
        foreach (var player in live)
        {
            var id = Id(player);
            var level = _match.Level(id, RandomCatalog.Tiga);
            if (level == 0 || _tigaUsed.Contains(id) || player.PlayerPawn.Value is not { AbsOrigin: { } origin } subject)
                continue;
            var observer = live.Where(other => Enemy(other, player) && other.PlayerPawn.Value is { IsValid: true } pawn &&
                    SeesTiga(pawn, subject))
                .OrderBy(other => Distance(origin, other.PlayerPawn.Value?.AbsOrigin)).ThenBy(other => other.Slot).FirstOrDefault();
            if (observer is null) continue;
            _tigaUsed.Add(id);
            var target = Id(observer);
            var seconds = level switch { 1 => 2, 2 => 3, _ => 5 };
            _tigaWhite[id] = (target, observer.PlayerPawn.Raw, now + seconds);
        }
    }

    private static bool SeesTiga(CCSPlayerPawn viewer, CCSPlayerPawn subject)
    {
        if (viewer.AbsOrigin is not { } a || subject.AbsOrigin is not { } b) return false;
        var eye = new Vector(a.X, a.Y, a.Z + viewer.ViewOffset.Z);
        var upper = new Vector(b.X, b.Y, b.Z + Math.Max(24, subject.ViewOffset.Z));
        var lower = new Vector(b.X, b.Y, b.Z + 28);
        var pitch = viewer.EyeAngles.X * MathF.PI / 180;
        var yaw = viewer.EyeAngles.Y * MathF.PI / 180;
        var horizontal = 90f;
        if (viewer.IsScoped && viewer.WeaponServices?.ActiveWeapon.Value is { IsValid: true } weapon &&
            weapon.As<CCSWeaponBase>().VData is { ZoomFOV1: > 0 } scoped)
            horizontal = weapon.As<CCSWeaponBaseGun>().ZoomLevel >= 2 && scoped.ZoomFOV2 > 0 ? scoped.ZoomFOV2 : scoped.ZoomFOV1;
        var tangent = MathF.Tan(horizontal * MathF.PI / 360);
        bool VisiblePoint(Vector point)
        {
            var dx = point.X - eye.X;
            var dy = point.Y - eye.Y;
            var dz = point.Z - eye.Z;
            var plane = dx * MathF.Cos(yaw) + dy * MathF.Sin(yaw);
            var forward = plane * MathF.Cos(pitch) - dz * MathF.Sin(pitch);
            var side = -dx * MathF.Sin(yaw) + dy * MathF.Cos(yaw);
            var vertical = plane * MathF.Sin(pitch) + dz * MathF.Cos(pitch);
            if (forward <= 0 || MathF.Abs(side) > forward * tangent ||
                MathF.Abs(vertical) > forward * tangent * 0.75f) return false;
            var trace = Trace.TraceEndShape(eye, point, viewer);
            return !trace.IsAllSolid && (trace.Fraction >= 0.98f || trace.HitEntity()?.EntityHandle.Raw == subject.EntityHandle.Raw) &&
                !CaorenCupSmokeCoverage.Obscures(eye, point);
        }
        return VisiblePoint(upper) || VisiblePoint(lower);
    }

    private void TrackPearlThrow(CCSPlayerController player)
    {
        var id = Id(player);
        var usage = _match.Usage(id, RandomCatalog.EnderPearl);
        if (_match.Level(id, RandomCatalog.EnderPearl) > 0 && !OldEra(player) &&
            usage.Used < 3 && usage.NextAllowed <= Server.CurrentTime && !_blackHoles.ContainsKey(player.PlayerPawn.Raw))
            _pearlThrows[player.PlayerPawn.Raw] = new(id, player.PlayerPawn.Raw, _match.Round, Server.CurrentTime);
    }

    private void TrackPearlProjectile(CEntityInstance entity)
    {
        if (entity.DesignerName != "decoy_projectile") return;
        var handle = new CHandle<CDecoyProjectile>(entity.EntityHandle.Raw);
        var round = _match.RoundId;
        Server.NextFrame(() =>
        {
            if (!IsRunning || !_match.RoundOpen || round != _match.RoundId ||
                handle.Value is not { IsValid: true } decoy || _generatedProjectiles.ContainsKey(handle.Raw) ||
                !_pearlThrows.TryGetValue(decoy.Thrower.Raw, out var pearl) || Server.CurrentTime - pearl.Thrown > 0.25f) return;
            _pearlThrows.Remove(decoy.Thrower.Raw);
            _pearls[(int)decoy.Index] = (handle.Raw, pearl);
        });
    }

    private HookResult OnPearlStarted(EventDecoyStarted e, GameEventInfo info)
    {
        if (!IsRunning || !_match.RoundOpen || !_pearls.Remove(e.Entityid, out var decoy) ||
            !_projectileHandles.TryGetValue(e.Entityid, out var current) || decoy.Handle != current)
            return HookResult.Continue;
        var pearl = decoy.Cast;
        if (_match.Round != pearl.Round || Server.CurrentTime - pearl.Thrown > 15 ||
            e.Userid is not { IsValid: true, PawnIsAlive: true } player || Id(player) != pearl.Owner ||
            player.PlayerPawn.Raw != pearl.Pawn || _match.Level(pearl.Owner, RandomCatalog.EnderPearl) == 0 ||
            player.PlayerPawn.Value is not { MoveType: MoveType_t.MOVETYPE_WALK } pawn ||
            _pearlNavUnavailable || OldEra(player)) return HookResult.Continue;
        var impact = new Vector(e.X, e.Y, e.Z);
        if (!RealPearlImpact(pawn, impact)) return HookResult.Continue;
        try
        {
            var landing = FindPearlLanding(pawn, impact);
            if (landing is null) return HookResult.Continue;
            Effect(pearl.Owner, RandomCatalog.EnderPearl, 3, 4, () =>
            {
                var origin = pawn.AbsOrigin == null ? null : SnapshotReferencePosition(pawn.AbsOrigin);
                pawn.Teleport(landing, null, new Vector(0, 0, 0));
                if (!RandomVisualRules.Arrived(Distance(landing, pawn.AbsOrigin))) return false;
                if (Capturing)
                {
                    var actor = ActorStats(pearl.Owner);
                    actor.Pearl = origin != null && Distance(origin, landing) >= 1000 &&
                        !_referenceBleeding.ContainsKey(pawn.EntityHandle.Raw) && actor.LastBurn + 1 < Server.CurrentTime
                        ? Server.CurrentTime : -1;
                    actor.ForcedUntil = Server.CurrentTime + .5f;
                    if (origin != null) _match.Combat(pearl.Owner, "travel", (int)Distance(origin, landing), RandomCatalog.EnderPearl);
                }
                WriteRoundHealth(pawn, pawn.MaxHealth, RandomThirdRules.PearlHealth(pawn.Health));
                return true;
            });
        }
        catch (Exception error)
        {
            _pearlNavUnavailable = true;
            Logger.LogError(error, "末影珍珠无法验证地图导航，本图取消传送且不扣血");
        }
        return HookResult.Continue;
    }

    private static bool RealPearlImpact(CCSPlayerPawn pawn, Vector point)
    {
        if (!float.IsFinite(point.X) || !float.IsFinite(point.Y) || !float.IsFinite(point.Z)) return false;
        var ground = Trace.TraceEndShape(new(point.X, point.Y, point.Z + 8), new(point.X, point.Y, point.Z - 48), pawn);
        return !ground.IsAllSolid && ground.Fraction < 1;
    }

    private static Vector? FindPearlLanding(CCSPlayerPawn pawn, Vector impact)
    {
        var areas = CCSNavArea.GetAllNavAreas();
        Vector? Stand(Vector candidate)
        {
            var above = new Vector(candidate.X, candidate.Y, candidate.Z + 16);
            var below = new Vector(candidate.X, candidate.Y, candidate.Z - 28);
            var ground = Trace.TraceEndShape(above, below, pawn);
            if (ground.IsAllSolid || ground.Fraction >= 1) return null;
            var floor = ground.EndPos;
            var spot = new Vector(floor.X, floor.Y, floor.Z + 1);
            var hull = Trace.TraceHullShape(spot, new(spot.X, spot.Y, spot.Z + 1),
                pawn.Collision.Mins, pawn.Collision.Maxs, pawn);
            return !hull.IsAllSolid && hull.Fraction >= 0.99f ? spot : null;
        }
        if (areas.Any(area => area.ContainsPoint(impact, 20)) && Stand(impact) is { } direct) return direct;
        return areas.SelectMany(area =>
            {
                var edge = area.GetClosestPoint(impact);
                var center = area.Center;
                return new[] { edge, new Vector(edge.X * 0.8f + center.X * 0.2f,
                    edge.Y * 0.8f + center.Y * 0.2f, edge.Z * 0.8f + center.Z * 0.2f), center };
            })
            .Where(candidate => Distance(impact, candidate) <= 120)
            .Select(Stand).Where(point => point is not null && Distance(impact, point) <= 120)
            .MinBy(point => Distance(impact, point));
    }

    private void ResetThirdIntel()
    {
        _pearlThrows.Clear();
        _pearls.Clear();
        _tigaWhite.Clear();
        _tigaUsed.Clear();
        _thirdIntelTick = 0;
    }
}
