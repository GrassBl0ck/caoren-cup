using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Vec = System.Numerics.Vector3;

namespace CaorenCup.Gamemodes.Random;

public sealed partial class CaorenCupRandomPlugin
{
    private sealed class BattleHit(string owner, string card, string weapon, int group, float baseline,
        float bonus, float submitted, bool airborne, bool gun)
    {
        public readonly string Owner = owner, Card = card, Weapon = weapon;
        public readonly int Tick = Server.TickCount, Group = group;
        public readonly bool Airborne = airborne, Gun = gun;
        public readonly float Base = baseline, Bonus = bonus, Submitted = submitted;
        public int Theoretical;
        public bool Killed;
    }

    private sealed class Shot(int tick)
    {
        public readonly int Tick = tick;
        public bool Hit, Near;
    }

    private void TraceAttack(CCSPlayerController shooter)
    {
        if (!Capturing || !PlayingHuman(shooter)) return;
        var actor = ActorStats(Id(shooter));
        if (!ReferenceCloaked(shooter)) return;
        actor.UncloakTick = Server.TickCount;
        actor.AmbushTarget = null;
        actor.AmbushUntil = Server.CurrentTime + 1.5f;
    }

    private void NoteAttack(CCSPlayerController owner, CCSPlayerController target, CTakeDamageInfo info,
        string weapon, int group, float baseline, float nukeBonus)
    {
        if (!Capturing || !PlayingHuman(owner) || !PlayingHuman(target) || !Enemy(owner, target) ||
            IsBattleTestFor(target)) return;
        var id = Id(owner);
        var card = _scriptCards.GetValueOrDefault(info.Handle) ??
            _generatedProjectiles.GetValueOrDefault(info.Inflictor.Raw)?.Card ??
            _fireProof.GetValueOrDefault(info.Inflictor.Raw) ?? "";
        bool gun = card.Length == 0 && CaorenCupDamageSources.IsGun(weapon);
        var hit = new BattleHit(id, card, weapon, group, baseline, nukeBonus, info.Damage,
            owner.PlayerPawn.Value is { } source && (source.Flags & (uint)PlayerFlags.FL_ONGROUND) == 0, gun);
        _battleHits[target.PlayerPawn.Raw] = hit;
        if (gun || card.Length == 0 && IsKnife(weapon))
        {
            var actor = ActorStats(id);
            if (actor.UncloakTick == hit.Tick) actor.AmbushTarget ??= Id(target);
        }
    }

    private void CountShotHit(string id, string target, BattleHit hit)
    {
        var actor = ActorStats(id);
        var shots = actor.Shots.GetValueOrDefault(target);
        if (shots.Last == hit.Tick && shots.Count > 0) return;
        actor.Shots[target] = (hit.Tick, shots.Count + 1);
        if (_shotTraces.TryGetValue(id, out var shot) && shot.Tick == hit.Tick) shot.Hit = true;
        if (hit.Group is 6 or 7 && _match.Level(id, ReferenceBuffs.LegHit) > 0)
            _match.Combat(id, "hits", card: ReferenceBuffs.LegHit);
        if (hit.Group == 1 && IsSniper(hit.Weapon) && _match.Level(id, RandomCatalog.Sniper) > 0)
            _match.Combat(id, "hits", card: RandomCatalog.Sniper);
    }

    private void ConfirmHit(CCSPlayerController owner, CCSPlayerController target, int lost, float theoretical)
    {
        if (!Capturing || lost <= 0 || !PlayingHuman(owner) || !PlayingHuman(target)) return;
        string id = Id(owner), victim = Id(target);
        var receiver = ActorStats(victim);
        bool special = _match.Level(victim, RandomCatalog.OldEra) > 0 || _match.Level(victim, RandomCatalog.HalfLife) > 0;
        int old = receiver.SpecialDamage.GetValueOrDefault(id);
        int credit = BattleRules.Credited(lost, old, special);
        _match.Combat(id, "honorDamage", credit);
        if (special) receiver.SpecialDamage[id] = old + credit;
        else
        {
            receiver.LifeLoss += lost;
            _match.Combat(id, "emptyDamage", lost);
        }
        if (!_battleHits.TryGetValue(target.PlayerPawn.Raw, out var hit) || hit.Owner != id || hit.Tick != Server.TickCount)
            return;
        if (hit.Gun)
        {
            ActorStats(id).AnyGunDamage = true;
            CountShotHit(id, victim, hit);
            _match.MaxCombat(id, "hitPeak", lost);
            hit.Theoretical = Math.Max(lost, (int)MathF.Round(theoretical));
            if (hit.Killed) _match.MaxCombat(id, "shotPeak", hit.Theoretical);
        }
        if (RandomReferenceRules.IsIncendiary(hit.Weapon) || hit.Card == ReferenceBuffs.ToxicSmoke)
            receiver.LastBurn = Server.CurrentTime;
        if (RandomReferenceRules.IsIncendiary(hit.Weapon)) _match.Combat(id, "fireDamage", lost);
        if (hit.Card == ReferenceBuffs.ToxicSmoke) _match.Combat(id, "smokeDamage", lost);
        if (hit.Card == ReferenceBuffs.Bleed) _match.Combat(id, "bleedDamage", lost);
        var split = BattleRules.Split(lost, hit.Base, hit.Bonus, hit.Submitted);
        if (split.Extra > 0) _match.Combat(id, "bonusDamage", split.Extra, RandomCatalog.Nuke);
        if (hit.Card.Length == 0) return;
        _match.Combat(id, "cardDamage", split.Direct, hit.Card);
        _match.MaxCombat(id, "topDamage", split.Direct, hit.Card);
        _match.Combat(id, "hits", card: hit.Card);
    }

    private void StartTrace(CCSPlayerController player)
    {
        if (!Capturing || !PlayingHuman(player)) return;
        var id = Id(player);
        FinishTrace(id, ActorStats(id));
        _shotTraces[id] = new(Server.TickCount);
        if (_match.Level(id, "ammo_coupon") > 0) _match.Combat(id, "shots", card: "ammo_coupon");
        if (_match.Level(id, "fast_trigger") > 0) _match.Combat(id, "relatedShots", card: "fast_trigger");
        if (_match.Level(id, "mobile_accuracy") > 0 && player.PlayerPawn.Value?.AbsVelocity.Length2D() > 1)
            _match.Combat(id, "relatedShots", card: "mobile_accuracy");
        if (_match.Level(id, "recoil_control") > 0) _match.Combat(id, "relatedShots", card: "recoil_control");
    }

    private void FinishTrace(string id, BattleActor actor)
    {
        if (!_shotTraces.Remove(id, out var shot)) return;
        if (!shot.Hit && shot.Near) _match.MaxCombat(id, "nearMiss", ++actor.NearStreak);
        else actor.NearStreak = 0;
    }

    private void TraceMiss(CCSPlayerController? shooter, EventBulletImpact impact)
    {
        if (!Capturing || !PlayingHuman(shooter) ||
            !_shotTraces.TryGetValue(Id(shooter!), out var shot) || shot.Hit || shot.Near ||
            shot.Tick != Server.TickCount || shooter!.PlayerPawn.Value is not { AbsOrigin: { } origin } pawn) return;
        var from = World(origin) + Vec.UnitZ * pawn.ViewOffset.Z;
        var ray = new Vec(impact.X, impact.Y, impact.Z) - from;
        float length = ray.LengthSquared();
        if (length < 1) return;
        foreach (var target in Utilities.GetPlayers())
        {
            if (!PlayingHuman(target) || !target.PawnIsAlive || !Enemy(shooter, target) ||
                target.PlayerPawn.Value is not { AbsOrigin: { } at } body) continue;
            var min = World(at) + World(body.Collision.Mins);
            var max = World(at) + World(body.Collision.Maxs);
            var center = (min + max) / 2;
            var point = from + ray * Math.Clamp(Vec.Dot(center - from, ray) / length, 0, 1);
            var closest = Vec.Clamp(point, min, max);
            if (Vec.DistanceSquared(point, closest) > 30 * 30) continue;
            var trace = Trace.TraceEndShape(new(from.X, from.Y, from.Z), new(closest.X, closest.Y, closest.Z), pawn,
                new TraceOptions { InteractsWith = Masks.Shot });
            if (trace.IsAllSolid || trace.Fraction < .99f && trace.HitEntity()?.EntityHandle.Raw != body.EntityHandle.Raw)
                continue;
            shot.Near = true;
            break;
        }
    }

    private void CreditHealing(CCSPlayerPawn pawn, int restored, string card, string? healer)
    {
        if (!Capturing || restored <= 0 || Controller(pawn) is not { } target || !PlayingHuman(target)) return;
        var id = Id(target);
        bool other = healer != null && healer != id;
        var actor = healer ?? id;
        if (_manualCasts.Contains((actor, card)) || IsBattleTestFor(target)) return;
        _match.Combat(actor, other ? "healTeam" : "healSelf", restored);
        if (card.Length == 0) return;
        _match.Combat(actor, other ? "teammateHeal" : "healing", restored, card);
        _match.Combat(actor, "triggers", card: card);
        if (card == "lifesteal") _match.Combat(actor, "drain", restored);
        if (card == ReferenceBuffs.Medic && pawn.Health - restored < 10) _match.Combat(actor, "healedCritical");
    }
}
