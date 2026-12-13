using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Gamemodes.Random;

public sealed partial class CaorenCupRandomPlugin
{
    private sealed record ReferencePosition(float Time, Vector Origin);

    private readonly Dictionary<uint, Queue<ReferencePosition>> _referencePositions = [];
    private readonly Dictionary<uint, (byte Side, float Until)> _referenceCloak = [];
    private readonly Dictionary<uint, (float Until, float PenaltyUntil, int ExtraHealth)> _referenceOverdrive = [];
    private readonly Dictionary<uint, (float Until, float OriginalStepTime)> _referenceSilence = [];
    private readonly Dictionary<string, float> _referenceRespawnCooldown = new(StringComparer.Ordinal);
    private float _nextReferenceSmoke;

    private void ClearReferenceLife(CCSPlayerController player, bool newLife = true)
    {
        var raw = player.PlayerPawn.Raw;
        if (newLife) _visuals.ClearPlayer(player.EntityHandle.Raw);
        _referencePositions.Remove(raw);
        _referenceCloak.Remove(raw);
        _referenceInsight.Remove(raw);
        _referenceOverdrive.Remove(raw);
        _referenceGrenadeDue.Remove(raw);
        RestoreReferenceSilence(player, raw);
    }

    private void ResetReferenceUsage(CCSPlayerController player, string key)
    {
        var raw = player.PlayerPawn.Raw;
        if (key is "" or ReferenceBuffs.EarthWall)
            _visuals.End(raw, ReferenceBuffs.EarthWall);
        if (key is "" or ReferenceBuffs.Respawn)
            _visuals.End(player.EntityHandle.Raw, ReferenceBuffs.Respawn);
        if (key == "")
        {
            ClearReferenceLife(player, newLife: false);
            _referenceWallPrepared.Remove(raw);
            _referenceRespawnCooldown.Remove(Id(player));
            return;
        }
        if (key == ReferenceBuffs.Shadow) _referenceCloak.Remove(raw);
        if (key == ReferenceBuffs.SilentSteps) RestoreReferenceSilence(player, raw);
        if (key == ReferenceBuffs.Insight) _referenceInsight.Remove(raw);
        if (key == ReferenceBuffs.Overdrive) _referenceOverdrive.Remove(raw);
        if (key == ReferenceBuffs.TimedGrenade) _referenceGrenadeDue.Remove(raw);
        if (key == ReferenceBuffs.EarthWall) _referenceWallPrepared.Remove(raw);
        if (key == ReferenceBuffs.Respawn) _referenceRespawnCooldown.Remove(Id(player));
    }

    private void RestoreReferenceSilence(CCSPlayerController player, uint raw)
    {
        if (_referenceSilence.Remove(raw, out var state) &&
            player.PlayerPawn.Value?.MovementServices?.As<CCSPlayer_MovementServices>() is { } movement)
            movement.StepSoundTime = Math.Max(0, state.OriginalStepTime);
    }

    private bool ApplyReferenceCloak(CCSPlayerController player, int level)
    {
        if (player.PlayerPawn.Value is not { IsValid: true } pawn) return false;
        _referenceCloak[pawn.EntityHandle.Raw] = (player.TeamNum, Server.CurrentTime + RandomReferenceRules.Tier(level, 4, 6, 10));
        return true;
    }

    private bool ReferenceCloaked(CCSPlayerController actor)
    {
        return _referenceCloak.TryGetValue(actor.PlayerPawn.Raw, out var cloak) && cloak.Side == actor.TeamNum &&
            cloak.Until > Server.CurrentTime && actor.PawnIsAlive && _match.Level(Id(actor), ReferenceBuffs.Shadow) > 0;
    }

    private void FilterReferenceCloak(CCheckTransmitInfoList list)
    {
        if (!IsRunning || !_match.RoundOpen || _referenceCloak.Count == 0) return;
        var cloaked = Utilities.GetPlayers().Where(Participant).Where(ReferenceCloaked).ToArray();
        foreach (var (info, viewer) in list)
            foreach (var actor in cloaked)
            {
                if (viewer is null || !Enemy(viewer, actor) || actor.PlayerPawn.Value is not { IsValid: true } pawn) continue;
                info.TransmitEntities.Remove(pawn);
                info.TransmitAlways.Remove(pawn);
                if (pawn.WeaponServices is not { } weapons) continue;
                foreach (var handle in weapons.MyWeapons)
                    if (handle.Value is { IsValid: true } weapon)
                    {
                        info.TransmitEntities.Remove(weapon);
                        info.TransmitAlways.Remove(weapon);
                    }
            }
    }

    private void ClearReferenceRadar(CCSPlayerController player, CCSPlayerPawn pawn)
    {
        if (!ReferenceCloaked(player)) return;
        var spotted = pawn.EntitySpottedState;
        if (!spotted.Spotted && !spotted.SpottedByMask.ContainsAnyExcept(0u)) return;
        spotted.Spotted = false;
        spotted.SpottedByMask.Clear();
        Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_entitySpottedState");
    }

    private bool ApplyReferenceSilence(CCSPlayerController player, int level)
    {
        if (!_referenceSoundFilter || player.PlayerPawn.Value is not { IsValid: true } pawn ||
            pawn.MovementServices?.As<CCSPlayer_MovementServices>() is not { } movement) return false;
        var until = Server.CurrentTime + RandomReferenceRules.Tier(level, 8, 10, 15);
        _referenceSilence[pawn.EntityHandle.Raw] = (until, movement.StepSoundTime);
        TickReferenceSilence(player, pawn, Server.CurrentTime);
        return true;
    }

    private void TickReferenceSilence(CCSPlayerController player, CCSPlayerPawn pawn, float now)
    {
        var raw = pawn.EntityHandle.Raw;
        if (!_referenceSilence.TryGetValue(raw, out var state) ||
            pawn.MovementServices?.As<CCSPlayer_MovementServices>() is not { } movement) return;
        if (now >= state.Until || _match.Level(Id(player), ReferenceBuffs.SilentSteps) == 0)
        {
            movement.StepSoundTime = Math.Max(0, state.OriginalStepTime);
            _referenceSilence.Remove(raw);
            return;
        }
        movement.StepSoundTime = Math.Max(movement.StepSoundTime, 1000);
        movement.MadeFootstepNoise = false;
    }

    private void ResetReferenceSilence()
    {
        foreach (var (raw, state) in _referenceSilence)
            if (new CHandle<CCSPlayerPawn>(raw).Value?.MovementServices?.As<CCSPlayer_MovementServices>() is { } movement)
                movement.StepSoundTime = Math.Max(0, state.OriginalStepTime);
        _referenceSilence.Clear();
    }

    private bool ApplyReferenceOverdrive(CCSPlayerController player, int level)
    {
        if (player.PlayerPawn.Value is not { IsValid: true } pawn ||
            _match.Level(Id(player), RandomCatalog.OldEra) > 0 || _match.Level(Id(player), RandomCatalog.HalfLife) > 0) return false;
        var until = Server.CurrentTime + RandomReferenceRules.Tier(level, 6, 8, 10);
        _referenceOverdrive[pawn.EntityHandle.Raw] = (until, until + 5, RandomReferenceRules.Tier(level, 50, 75, 100));
        ApplyPawnAttributes(player);
        return true;
    }

    private int ReferenceOverdrivePhase(CCSPlayerController player) =>
        _referenceOverdrive.TryGetValue(player.PlayerPawn.Raw, out var status) && _match.Level(Id(player), ReferenceBuffs.Overdrive) > 0
            ? Server.CurrentTime < status.Until ? 1 : Server.CurrentTime < status.PenaltyUntil ? -1 : 0
            : 0;

    private int ReferenceHealthBonus(CCSPlayerController player) =>
        (ReferenceOverdrivePhase(player) == 1 ? _referenceOverdrive[player.PlayerPawn.Raw].ExtraHealth : 0) +
        (_match.Level(Id(player), ReferenceBuffs.ChickenGrowth) > 0 ? _match.Growth(Id(player), ReferenceBuffs.ChickenGrowth) * 25 : 0);

    private static Vector SnapshotReferencePosition(Vector point) => new(point.X, point.Y, point.Z);

    private static bool ReferenceClearLanding(CCSPlayerPawn pawn, Vector at, CBaseEntity? ignore = null)
    {
        if (!float.IsFinite(at.X) || !float.IsFinite(at.Y) || !float.IsFinite(at.Z)) return false;
        var options = new TraceOptions { InteractsWith = Masks.PlayerSolid };
        var start = new Vector(at.X, at.Y, at.Z + 1);
        var ground = Trace.TraceEndShape(new(at.X, at.Y, at.Z + 8), new(at.X, at.Y, at.Z - 18), ignore ?? pawn, options);
        if (ground.IsAllSolid || ground.Fraction >= 1 || ground.Normal.Z < 0.7f ||
            ground.HitEntity()?.DesignerName == "player") return false;
        var test = Trace.TraceHullShape(start, new(at.X, at.Y, at.Z + 2), pawn.Collision.Mins, pawn.Collision.Maxs, ignore ?? pawn, options);
        return !test.IsAllSolid && test.Fraction >= 0.99f;
    }

    private void ObserveReferencePosition(CCSPlayerController player, CCSPlayerPawn pawn, float now)
    {
        ClearReferenceRadar(player, pawn);
        if (_match.Level(Id(player), ReferenceBuffs.Rewind) == 0) return;
        if (!_referencePositions.TryGetValue(player.PlayerPawn.Raw, out var frames))
            _referencePositions[player.PlayerPawn.Raw] = frames = new();
        while (frames.TryPeek(out var expired) && expired.Time < now - 4) frames.Dequeue();
        if ((pawn.Flags & (uint)PlayerFlags.FL_ONGROUND) == 0 || pawn.AbsOrigin is not { } origin ||
            frames.Count > 0 && frames.Last().Time > now - 0.1f) return;
        frames.Enqueue(new(now, SnapshotReferencePosition(origin)));
    }

    private bool ApplyReferenceRewind(CCSPlayerController player, int actualDamage, int armorBefore)
    {
        var key = ReferenceBuffs.Rewind;
        var id = Id(player);
        var level = _match.Level(id, key);
        var targetTime = Server.CurrentTime - 3.5f;
        if (level == 0 || actualDamage <= 0 || player.PlayerPawn.Value is not
            { IsValid: true, Health: > 0, MoveType: MoveType_t.MOVETYPE_WALK } pawn ||
            !_referencePositions.TryGetValue(player.PlayerPawn.Raw, out var frames)) return false;
        var frame = frames.LastOrDefault(frame => frame.Time <= targetTime && frame.Time >= targetTime - 0.2f);
        if (frame is null || !ReferenceClearLanding(pawn, frame.Origin)) return false;
        return Effect(id, key, level, 0, () =>
        {
            pawn.Teleport(frame.Origin, null, new Vector(0, 0, 0));
            Heal(pawn, actualDamage);
            if (armorBefore > pawn.ArmorValue)
            {
                pawn.ArmorValue = armorBefore;
                Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_ArmorValue");
            }
            if (RandomVisualRules.Arrived(Distance(frame.Origin, pawn.AbsOrigin)))
                PlayerPulse(pawn, key, "rewind", level);
            return true;
        });
    }

    private bool ApplyReferenceSwap(CCSPlayerController source, CCSPlayerController target)
    {
        var id = Id(source);
        var level = _match.Level(id, ReferenceBuffs.Swap);
        if (level == 0 || !source.PawnIsAlive || !target.PawnIsAlive ||
            source.PlayerPawn.Value is not { MoveType: MoveType_t.MOVETYPE_WALK, IsDefusing: false, AbsOrigin: { } a } first ||
            target.PlayerPawn.Value is not { MoveType: MoveType_t.MOVETYPE_WALK, IsDefusing: false, AbsOrigin: { } b } second ||
            !ReferenceClearLanding(first, b, second) || !ReferenceClearLanding(second, a, first)) return false;
        var from = SnapshotReferencePosition(a);
        var to = SnapshotReferencePosition(b);
        return Effect(id, ReferenceBuffs.Swap, RandomReferenceRules.Tier(level, 5, 8, 10), RandomReferenceRules.SwapCooldownSeconds, () =>
        {
            first.Teleport(to, null, new Vector(0, 0, 0));
            second.Teleport(from, null, new Vector(0, 0, 0));
            if (RandomVisualRules.Arrived(Distance(to, first.AbsOrigin)) &&
                RandomVisualRules.Arrived(Distance(from, second.AbsOrigin)))
            {
                PlayerPulse(first, ReferenceBuffs.Swap, "swap", level);
                PlayerPulse(second, ReferenceBuffs.Swap, "swap", level);
            }
            return true;
        });
    }

    private bool QueueReferenceRespawn(CCSPlayerController player)
    {
        var id = Id(player);
        if (Server.CurrentTime < _referenceRespawnCooldown.GetValueOrDefault(id) ||
            player.PlayerPawn.Value?.AbsOrigin is not { } location ||
            !_match.TryReserve(id, ReferenceBuffs.Respawn, 1, 0, Server.CurrentTime, out var use)) return false;
        var controller = player.EntityHandle.Raw;
        var oldPawn = player.PlayerPawn.Raw;
        var side = player.TeamNum;
        var death = SnapshotReferencePosition(location);
        var visualRound = _visuals.Round;
        var waiting = VisualPlayer.From(player) with { Pawn = 0 };
        var due = Server.CurrentTime + 3;
        // The death hook runs before the engine switches the controller to dead.
        Server.NextWorldUpdate(() =>
        {
            if (visualRound == 0 || visualRound != _visuals.Round || !_match.IsPending(use) ||
                !player.IsValid || player.EntityHandle.Raw != controller || player.PawnIsAlive ||
                player.PlayerPawn.Raw != oldPawn || player.TeamNum != side || Server.CurrentTime >= due) return;
            _pendingVisuals[use] = (controller, ReferenceBuffs.Respawn);
            _visuals.Track(controller, ReferenceBuffs.Respawn, "wait", due, waiting, critical: true);
        });
        AddTimer(3, () =>
        {
            if (visualRound == _visuals.Round && _pendingVisuals.Remove(use))
                _visuals.End(controller, ReferenceBuffs.Respawn);
            if (!IsRunning || !_match.IsPending(use) || !player.IsValid || player.EntityHandle.Raw != controller ||
                player.TeamNum != side || player.PawnIsAlive || player.PlayerPawn.Raw != oldPawn ||
                _match.Level(id, ReferenceBuffs.Respawn) == 0 ||
                player.PlayerPawn.Value is not { IsValid: true } dead || !ReferenceClearLanding(dead, death))
            {
                _match.Cancel(use);
                return;
            }
            player.Respawn();
            if (Finish()) return;
            Server.NextWorldUpdate(() =>
            {
                if (!Finish()) _match.Cancel(use);
            });

            bool Finish()
            {
                if (!IsRunning || !_match.IsPending(use) || !player.IsValid || !player.PawnIsAlive ||
                    player.TeamNum != side || player.PlayerPawn.Value is not { IsValid: true } pawn) return false;
                return _match.Complete(use, () =>
                {
                    if (ReferenceClearLanding(pawn, death)) pawn.Teleport(death, null, new Vector(0, 0, 0));
                    _referenceRespawnCooldown[id] = Server.CurrentTime + 90;
                    return true;
                }, Server.CurrentTime);
            }
        }, TimerFlags.STOP_ON_MAPCHANGE);
        return true;
    }

    private void TickReferenceSmoke(CCSPlayerController[] players, float now)
    {
        if (now < _nextReferenceSmoke) return;
        _nextReferenceSmoke = now + 1;
        foreach (var owner in players)
        {
            var id = Id(owner);
            var level = _match.Level(id, ReferenceBuffs.ToxicSmoke);
            var amount = RandomReferenceRules.Tier(level, 4, 6, 8);
            if (amount == 0) continue;
            var smokes = _manualSmokes.Values.Where(smoke => smoke.Owner == id && smoke.Round == _match.Round)
                .Select(smoke => smoke.Handle.Value).OfType<CSmokeGrenadeProjectile>()
                .Where(smoke => smoke is { IsValid: true, DidSmokeEffect: true }).ToArray();
            foreach (var target in players)
            {
                if (!owner.PawnIsAlive || !target.PawnIsAlive || target.PlayerPawn.Value is not { AbsOrigin: { } origin } pawn) continue;
                var sample = new Vector(origin.X, origin.Y, origin.Z + 36);
                if (!smokes.Any(smoke => CaorenCupNativeEngine.SmokeContains(smoke, sample))) continue;
                if (Enemy(owner, target))
                {
                    DealBuffDamage(owner, pawn, amount, smokeLevel: level);
                }
                else if (owner.Slot != target.Slot && owner.TeamNum == target.TeamNum)
                {
                    if (Heal(pawn, amount) > 0)
                        _visuals.Pulse(ReferenceBuffs.ToxicSmoke, "heal", Server.CurrentTime + .65f,
                            VisualPlayer.From(target), VisualAudience.Affected, level);
                }
            }
        }
    }

    private bool ApplyReferenceDeathBlast(CCSPlayerController dead, Vector origin)
    {
        var id = Id(dead);
        return Effect(id, ReferenceBuffs.DeathBlast, 1, 0, () =>
        {
            var center = new Vector(origin.X, origin.Y, origin.Z + 32);
            ShowReferenceBlast(origin);
            foreach (var player in Utilities.GetPlayers().Where(Participant).ToArray())
            {
                if (player.Slot == dead.Slot || !player.PawnIsAlive ||
                    player.PlayerPawn.Value is not { AbsOrigin: { } to } pawn) continue;
                var feet = new Vector(to.X, to.Y, to.Z + 32);
                var distance = Distance(center, feet);
                if (distance >= 120) continue;
                var trace = Trace.TraceEndShape(center, feet, dead.PlayerPawn.Value);
                if (trace.IsAllSolid || trace.Fraction < 0.98f && trace.HitEntity()?.EntityHandle.Raw != pawn.EntityHandle.Raw) continue;
                DealBuffDamage(dead, pawn, Math.Max(1, (int)MathF.Round(65 * (1 - distance / 120))),
                    includeTeam: true);
            }
            return true;
        });
    }
}
