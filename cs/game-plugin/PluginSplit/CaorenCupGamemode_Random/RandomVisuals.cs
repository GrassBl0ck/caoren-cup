using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Gamemodes.Random;

public sealed partial class CaorenCupRandomPlugin
{
    private readonly RandomVisualSession _visuals = new(CaorenCupVisualEffects.Emit);

    private readonly Dictionary<BuffReservation, (uint Raw, string Key)> _pendingVisuals = [];

    public bool AllowsActorCue(CCSPlayerController viewer, CCSPlayerController actor) =>
        IsRunning && _match.RoundOpen && Participant(viewer) && Participant(actor) &&
        !ReferenceCloaked(actor) && !IsTigaWhite(viewer) &&
        _match.Level(Id(viewer), RandomCatalog.BlindMonk) == 0;

    private void SyncVisualReservations()
    {
        foreach (var (token, item) in _pendingVisuals)
        {
            if (_match.IsPending(token)) continue;
            _pendingVisuals.Remove(token);
            _visuals.End(item.Raw, item.Key);
        }
    }

    private static VisualPoint Point(Vector v) => new(v.X, v.Y, v.Z);

    private void EndVisualRound()
    {
        if (_visuals.Round != 0) CaorenCupVisualEffects.EndRound(RandomVisualSession.Mode, _visuals.Round);
        _pendingVisuals.Clear();
        _visuals.Reset(0);
    }

    private void Status(VisualPlayer who, string key, string state, double until, int level = 1,
        float value = 0, bool critical = false, bool world = false)
    {
        if (_visuals.Round == 0) return;
        if (until <= Server.CurrentTime || level <= 0)
        {
            _visuals.End(who.Pawn, key);
            return;
        }
        _visuals.Track(who.Pawn, key, state, (float)until, who, VisualChannel.Hud, level, value, critical);
        if (world) _visuals.Track(who.Pawn, key, state, (float)until, who, VisualChannel.World, level, value, critical);
    }

    private void PlayerPulse(CCSPlayerPawn pawn, string key, string state, int level = 1)
    {
        if (_visuals.Round == 0 || pawn is not { IsValid: true, Health: > 0, AbsOrigin: { } position } ||
            Controller(pawn) is not { PawnIsAlive: true } player || player.PlayerPawn.Raw != pawn.EntityHandle.Raw) return;
        var who = VisualPlayer.From(player);
        if (key == RandomCatalog.QuickScrape && state == "up")
            _visuals.Pulse(key, state, Server.CurrentTime + .35f, who, VisualAudience.Scene,
                level, position: Point(position));
        _visuals.Pulse(key, state, Server.CurrentTime + .5f, who, VisualAudience.Affected, level);
    }

    internal static float ScanWarningUntil(List<Scan> scans, byte team, float now)
    {
        foreach (var scan in scans)
            if (scan.Team != team && scan.Next > now && scan.Next - now <= 1)
                return scan.Next;
        return 0;
    }

    private void SyncPlayerVisuals(CCSPlayerController player, string id, PassiveState passive, float now)
    {
        if (_visuals.Round == 0 || !player.PawnIsAlive || player.PlayerPawn.Raw != passive.Pawn) return;
        var who = VisualPlayer.From(player);
        var raw = who.Pawn;
        const float ongoing = float.MaxValue; // No countdown: condition ends the effect.
        Status(who, RandomCatalog.DuelDomain, "active", DuelBoosted(id, now) ? _western.End : 0);
        if (_roundHealth.TryGetValue(id, out var health) && health.Key == RandomCatalog.HalfLife &&
            _match.Level(id, RandomCatalog.HalfLife) > 0 && _match.Level(id, RandomCatalog.OldEra) == 0)
            Status(who, RandomCatalog.HalfLife, "halve", health.Next);
        else _visuals.End(raw, RandomCatalog.HalfLife);

        if (_openings.TryGetValue(id, out var opening) && opening.Until > now)
            Status(who, RandomCatalog.FirstStrike, opening.DealtFirst ? "attack" : "vulnerable", opening.Until,
                _match.Level(id, RandomCatalog.FirstStrike));
        else _visuals.End(raw, RandomCatalog.FirstStrike);

        Status(who, RandomCatalog.Wager, "exposed", _wagers.Open(id, now) ? _wagers.Expires : 0, critical: true);
        var warningUntil = _scans.Count == 0 ? 0 : ScanWarningUntil(_scans, player.TeamNum, now);
        Status(who, ReferenceBuffs.Insight, "scan", warningUntil, critical: true);
        var phase = ReferenceOverdrivePhase(player);
        if (phase != 0)
        {
            var active = _referenceOverdrive[raw];
            Status(who, ReferenceBuffs.Overdrive, phase > 0 ? "overdrive" : "weak",
                phase > 0 ? active.Until : active.PenaltyUntil, _match.Level(id, ReferenceBuffs.Overdrive), critical: true);
        }
        else _visuals.End(raw, ReferenceBuffs.Overdrive);

        if (ReferenceCloaked(player))
            Status(who, ReferenceBuffs.Shadow, "hidden", _referenceCloak[raw].Until,
                _match.Level(id, ReferenceBuffs.Shadow), critical: true);
        else _visuals.End(raw, ReferenceBuffs.Shadow);
        if (!passive.Insurance.Blocks(_match.Round, now) || _match.Level(id, "death_insurance") == 0)
            _visuals.End(raw, "death_insurance");

        var ready = passive.ForwardSince > 0 && RandomVisualRules.RamReady(now, passive.ForwardSince,
            _match.Usage(id, "battering_ram"));
        Status(who, "battering_ram", "ready", ready ? ongoing : 0);
        var effect = RandomVisualRules.Primary(
            ReferenceCloaked(player) || _blackHoles.ContainsKey(raw) || passive.Insurance.Blocks(_match.Round, now) ||
                ReviveProtected(player) || phase < 0 || _wagers.Open(id, now),
            _shields.TryGetValue(id, out var barrier) && barrier.Shield.FlashUntil > now,
            ready, _rocketFuel.TryGetValue(id, out var fuel) && fuel.Thrusting, phase > 0,
            _drain.TryGetValue(id, out var drain) && drain.Pawn == raw && drain.Until > now);
        if (effect.Length == 0) _visuals.End(raw, "primary", VisualChannel.World);
        else _visuals.Track(raw, "primary", effect, ongoing, who, VisualChannel.World);
    }

    private void BreakCloak(CCSPlayerController player)
    {
        var raw = player.PlayerPawn.Raw;
        if (!_referenceCloak.Remove(raw, out var cloak)) return;
        _visuals.End(raw, ReferenceBuffs.Shadow);
        var level = _match.Level(Id(player), ReferenceBuffs.Shadow);
        if (level > 0 && player.PawnIsAlive && player.TeamNum == cloak.Side && cloak.Until > Server.CurrentTime)
            _visuals.Pulse(ReferenceBuffs.Shadow, "reveal", Server.CurrentTime + .55f, VisualPlayer.From(player),
                VisualAudience.Self, level);
    }

    private void PreviewWall(CCSPlayerController owner, float until, int level)
    {
        if (_visuals.Round == 0) return;
        var who = VisualPlayer.From(owner);
        const string key = ReferenceBuffs.EarthWall;
        try
        {
            if (level > 0 && owner.PawnIsAlive &&
                owner.PlayerPawn.Value is { MoveType: MoveType_t.MOVETYPE_WALK, AbsOrigin: { } origin } pawn &&
                TryWallFootprint(pawn, origin, pawn.EyeAngles.Y, out var points, preview: true))
            {
                var yaw = pawn.EyeAngles.Y * MathF.PI / 180;
                Status(who, key, "preview", until, level);
                // Follow the same three floor samples as placement, without tracing hidden players.
                var facing = new VisualPoint(MathF.Cos(yaw), MathF.Sin(yaw), 0);
                for (var part = 0; part < points.Count; part++)
                    _visuals.Track(who.Pawn, key, "preview", until, who, VisualChannel.World, level,
                        position: Point(points[part]), direction: facing, part: part);
                return;
            }
        }
        catch (Exception)
        {
            // Failed preflight: do not advertise a valid position.
        }
        _visuals.End(who.Pawn, key, VisualChannel.World);
        Status(who, key, "invalid", until, level);
    }

    private void SyncSmokeVisuals(CCSPlayerController[] players)
    {
        foreach (var (raw, item) in _manualSmokes)
        {
            if (item.Round != _match.Round) continue;
            var level = item.Handle.Value is { IsValid: true, DidSmokeEffect: true } &&
                Array.Exists(players, owner => owner.PawnIsAlive && Id(owner) == item.Owner)
                ? _match.Level(item.Owner, ReferenceBuffs.ToxicSmoke) : 0;
            if (level > 0)
                _visuals.Track(raw, ReferenceBuffs.ToxicSmoke, "smoke", float.MaxValue, null, VisualChannel.World, level);
            else _visuals.End(raw, ReferenceBuffs.ToxicSmoke);
        }
    }

    private void SyncBleed(uint raw)
    {
        if (_visuals.Round == 0) return;
        if (_referenceBleeding.TryGetValue(raw, out var bleed) &&
            bleed.Victim.Value is { IsValid: true, Health: > 0 } pawn &&
            Controller(pawn) is { PawnIsAlive: true } player && player.PlayerPawn.Raw == raw)
            Status(VisualPlayer.From(player), ReferenceBuffs.Bleed, "bleed",
                RandomVisualRules.BleedUntil(bleed.Next, bleed.Ticks), bleed.Level);
        else _visuals.End(raw, ReferenceBuffs.Bleed);
    }

    private void ShowBlockedHit(CCSPlayerController attacker, CCSPlayerController victim, CCSPlayerPawn target,
        CTakeDamageInfo damage, int group, float amount)
    {
        if (_visuals.Round == 0) return;
        try
        {
            if (attacker.PlayerPawn.Value is not { IsValid: true, AbsOrigin: { } source } pawn ||
                target.AbsOrigin is not { } at || !(Distance(at, damage.DamagePosition) <= 110) ||
                !SeesTiga(pawn, target)) return;
            var eye = new Vector(source.X, source.Y, source.Z + pawn.ViewOffset.Z);
            var hit = damage.DamagePosition;
            var extend = 2 / Math.Max(1, Distance(eye, hit));
            var inside = new Vector(hit.X + (hit.X - eye.X) * extend, hit.Y + (hit.Y - eye.Y) * extend,
                hit.Z + (hit.Z - eye.Z) * extend);
            var trace = Trace.TraceEndShape(eye, inside, pawn, new TraceOptions { InteractsWith = Masks.Shot });
            var clear = !trace.IsAllSolid && trace.HitEntity()?.EntityHandle.Raw == target.EntityHandle.Raw;
            var blind = pawn.BlindUntilTime > Server.CurrentTime || IsTigaWhite(attacker) ||
                _match.Level(Id(attacker), RandomCatalog.BlindMonk) > 0;
            if (RandomVisualRules.BlockFeedback(group, amount, ReferenceCloaked(victim), blind, clear,
                    CaorenCupSmokeCoverage.Obscures(eye, hit)))
                _visuals.Pulse(ReferenceBuffs.HeadOnly, "blocked", Server.CurrentTime + .35f,
                    VisualPlayer.From(attacker), VisualAudience.Attacker, visibilityConfirmed: true);
        }
        catch (Exception)
        {
            // A failed visibility query must never reveal a hidden player or undo immunity.
        }
    }
}
