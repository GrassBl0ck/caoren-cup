using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Vec = System.Numerics.Vector3;

namespace CaorenCup.Gamemodes.Random;

public sealed partial class CaorenCupRandomPlugin
{
    private sealed class BattleActor
    {
        public int Team, Spree, OneHpKills, LifeLoss, LandingKills, ChickenKills, HoleKills, Duress;
        public float LastBurn = float.NegativeInfinity;
        public float Revived = -1, Pearl = -1, Dash = -1, Boost = -1, Flight = -1;
        public float LaunchZ, ForcedUntil, BlindUntil, LastSample, DiedAt, Seconds;
        public int HighestHealth, Fastest;
        public int UncloakTick = -1, LastJumpCount, NearStreak;
        public string? AmbushTarget, LastKiller, FlashOwner;
        public float AmbushUntil;
        public bool Saved, Living, ClutchBroken, RevivedClutch, RocketFlight;
        public readonly HashSet<string>[] Victims = [[], [], [], []];
        public readonly HashSet<string> ClutchVictims = [], Scanned = [];
        public readonly Dictionary<string, int> KilledBy = [];
        public readonly Dictionary<string, int> SpecialDamage = [];
        public readonly Dictionary<string, (int Last, int Count)> Shots = [];
        public bool AnyGunDamage;
        public uint Pawn;
    }

    private readonly Dictionary<string, BattleActor> _battle = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Killer, string Victim), int> _revenge = [];
    private readonly Dictionary<uint, BattleHit> _battleHits = [];
    private readonly Dictionary<nint, string> _scriptCards = [];
    private readonly HashSet<uint> _manualProjectiles = [];
    private readonly HashSet<(string Id, string Card)> _manualCasts = [];
    private readonly Dictionary<uint, Delivery> _deliveries = [];
    private readonly Dictionary<string, Shot> _shotTraces = [];
    private string? _lastChicken;
    private float _battleStart;
    private bool _battleOpen, _battleTesting;
    private readonly Dictionary<uint, int> _manualHitTick = [];
    private bool IsBattleTest => _battleTesting;
    private bool IsBattleTestFor(CCSPlayerController victim) => IsBattleTest ||
        _manualHitTick.GetValueOrDefault(victim.PlayerPawn.Raw, -1) == Server.TickCount;
    private bool Capturing => _battleOpen && !_battleTesting && _match.RoundOpen && !_match.Trading;
    private static int Ms(float seconds) => Math.Max(1, (int)MathF.Round(seconds * 1000));
    private static Vec World(Vector v) => new(v.X, v.Y, v.Z);
    private static bool PlayingHuman(CCSPlayerController? player) => Participant(player) && Human(player);

    private BattleActor ActorStats(string id)
    {
        if (!_battle.TryGetValue(id, out var actor)) _battle[id] = actor = new();
        return actor;
    }

    private void ResetBattleEvidence()
    {
        _battleOpen = false;
        _lastChicken = null;
        _battle.Clear();
        _battleHits.Clear();
        _revenge.Clear();
        _deliveries.Clear();
        _partialPush.Clear();
        _creditedPush.Clear();
        _shotTraces.Clear();
        _manualProjectiles.Clear();
        _manualCasts.Clear();
        _manualHitTick.Clear();
        _scriptCards.Clear();
        _fireProof.Clear();
    }

    // The effect has already succeeded. These facts must never pay coupons or award kills.
    private void RecordCardFact(string id, string card, string metric, int amount = 1)
    {
        if (!MatchJournal.Enabled || !Capturing || _manualCasts.Contains((id, card))) return;
        _match.RecordObservedFact(id, card, metric, amount);
    }

    private void StartBattleEvidence()
    {
        _battleStart = Server.CurrentTime;
        _battleOpen = true;
        foreach (var player in Utilities.GetPlayers().Where(PlayingHuman))
        {
            ObserveCombatant(player, _battleStart);
            var id = Id(player);
            foreach (var card in _match.Owned(id))
            {
                _match.Combat(id, "rounds", card: card.Key);
                if (!MatchJournal.Enabled) continue;
                if (card.Key == RandomCatalog.GrenadeReserve &&
                    _sentGrenadeLimits.TryGetValue(player.EntityHandle.Raw, out var sent) &&
                    sent.Total == RandomGrenadeCapacity.ClientLimits(card.Level, 0).Total &&
                    sent.Total > RandomGrenadeCapacity.DefaultTotal)
                    RecordCardFact(id, card.Key, "expandedOpenings");
                if (card.Key == RandomCatalog.Ant && _passives.TryGetValue(id, out var state) &&
                    state.Pawn == player.PlayerPawn.Raw && state.OriginalSize is float original &&
                    state.AppliedSize == RandomAttributes.BodyScale(original, 0, ant: true) &&
                    player.PlayerPawn.Value is { IsValid: true } pawn &&
                    pawn.CBodyComponent?.SceneNode?.GetSkeletonInstance().Scale == state.AppliedSize)
                    RecordCardFact(id, card.Key, "smallOpenings");
            }
        }
        Clutch();
    }

    private void ObserveCombatant(CCSPlayerController player, float now)
    {
        var id = Id(player);
        var actor = ActorStats(id);
        actor.Team = player.TeamNum;
        if (actor.Pawn != player.PlayerPawn.Raw)
        {
            actor.Pawn = player.PlayerPawn.Raw;
            actor.Spree = actor.OneHpKills = actor.LifeLoss = 0;
            actor.Shots.Clear();
            actor.SpecialDamage.Clear();
            actor.Revived = -1;
            actor.LastBurn = float.NegativeInfinity;
            actor.BlindUntil = 0;
            actor.LastSample = now;
        }
        actor.Living = player.PawnIsAlive && player.PlayerPawn.Value is { Health: > 0 };
    }

    private void Clutch()
    {
        Span<int> alive = stackalloc int[4];
        alive.Clear();
        foreach (var actor in _battle.Values)
            if (actor.Living && actor.Team is 2 or 3) alive[actor.Team]++;
        foreach (var actor in _battle.Values)
        {
            if (actor.Team is not (2 or 3)) continue;
            if (actor.Duress > 0 && alive[actor.Team] > (actor.Living ? 1 : 0))
                actor.ClutchBroken = true;
            if (actor.Duress > 0 || !actor.Living || alive[actor.Team] != 1) continue;
            actor.Duress = alive[5 - actor.Team];
            actor.RevivedClutch = actor.Revived >= 0;
        }
    }

    private void SuccessfulRevival(CCSPlayerController player)
    {
        if (!Capturing || !PlayingHuman(player)) return;
        var id = Id(player);
        ObserveCombatant(player, Server.CurrentTime);
        var actor = ActorStats(id);
        actor.Revived = Server.CurrentTime;
        actor.Duress = 0;
        actor.ClutchBroken = false;
        actor.ClutchVictims.Clear();
        actor.LifeLoss = actor.Spree = actor.OneHpKills = 0;
        actor.SpecialDamage.Clear();
        actor.Shots.Clear();
        foreach (var other in _battle.Values) other.Shots.Remove(id);
        actor.BlindUntil = 0;
        actor.Living = true;
        _match.Combat(id, "revives");
        _match.Combat(id, "triggers", card: ReferenceBuffs.Respawn);
        Clutch();
    }

    private void FinishBattleEvidence(int winner)
    {
        if (!Capturing) return;
        foreach (var player in Utilities.GetPlayers().Where(PlayingHuman))
        {
            var id = Id(player);
            var actor = ActorStats(id);
            _match.MaxCombat(id, "healthPeak", actor.HighestHealth);
            _match.MaxCombat(id, "speedPeak", actor.Fastest);
            foreach (var card in _match.Owned(id))
                if (actor.Seconds > 0) _match.Combat(id, "standing", Ms(actor.Seconds), card.Key);
            FinishTrace(id, actor);
            EndFlight(id, actor, Server.CurrentTime);
            bool won = player.TeamNum == winner;
            bool alive = actor.Living && player.PawnIsAlive && player.PlayerPawn.Value is { Health: > 0 };
            if (alive)
            {
                var pawn = player.PlayerPawn.Value!;
                _match.MaxCombat(id, "tankLife", actor.LifeLoss);
                if (pawn.Health <= 10) _match.Combat(id, "lowSurvive");
                if (actor.Saved)
                {
                    _match.Combat(id, "aliveSave");
                    _match.Combat(id, "survived", card: "death_insurance");
                    if (actor.Revived >= 0) _match.Combat(id, "savedRevivedAlive");
                }
                if (won && pawn.MaxHealth == 1 && _match.Level(id, RandomCatalog.HalfLife) > 0)
                    _match.Combat(id, "halfAliveWin");
            }
            if (!won) continue;
            if (actor.Revived >= 0) _match.Combat(id, "won", card: ReferenceBuffs.Respawn);
            if (_lastChicken == id) _match.Combat(id, "chickenClutch");
            if (!actor.AnyGunDamage)
                _match.MaxCombat(id, "noGunWin", actor.Victims.Skip(1).SelectMany(set => set).Distinct().Count());
            if (BattleRules.FourDistinct(actor.Victims)) _match.Combat(id, "allRounder");
            if (actor.Duress == 0 || actor.ClutchBroken) continue;
            _match.Combat(id, "clutchWin");
            if (actor.Duress < 3) continue;
            if (actor.RevivedClutch) _match.Combat(id, "reviveClutch");
            if (actor.ClutchVictims.Count < 3) continue;
            _match.MaxCombat(id, "clutchSize", actor.Duress);
            _match.MaxCombat(id, "clutchKills", actor.ClutchVictims.Count);
        }
        _battleOpen = false;
    }

    private void CaptureBattleDeath(EventPlayerDeath e, CCSPlayerController victim, bool direct)
    {
        if (!Capturing || !PlayingHuman(victim) || IsBattleTestFor(victim)) return;
        float now = Server.CurrentTime;
        var target = Id(victim);
        var dead = ActorStats(target);
        dead.Team = victim.TeamNum;
        dead.Living = false;
        dead.Spree = dead.OneHpKills = 0;
        EndFlight(target, dead, now);
        if (dead.Revived >= 0) Earliest(target, "reviveDeathMs", now - dead.Revived);
        if (dead.BlindUntil > dead.LastSample && now > dead.LastSample)
            _match.Combat(target, "blindMs", Ms(Math.Min(dead.BlindUntil, now) - dead.LastSample));
        if (direct && PlayingHuman(e.Attacker) && dead.Pearl >= 0 && now - dead.Pearl <= 1) Earliest(target, "pearlDeathMs", now - dead.Pearl);
        if (dead.Boost >= 0 && _referenceOverdrive.TryGetValue(victim.PlayerPawn.Raw, out var boost) && boost.Until > now) Earliest(target, "overdriveDeathMs", now - dead.Boost);
        dead.Boost = dead.Pearl = -1;
        var killer = e.Attacker;
        if (!PlayingHuman(killer) || !Enemy(killer, victim)) { Clutch(); return; }
        var id = Id(killer!);
        var actor = ActorStats(id);
        bool alive = actor.Living && killer!.PawnIsAlive && killer.PlayerPawn.Value is { Health: > 0 };
        var hit = _battleHits.GetValueOrDefault(victim.PlayerPawn.Raw);
        if (hit == null || hit.Owner != id || hit.Tick != Server.TickCount) hit = null;
        var damageCard = hit?.Card ?? "";
        bool gun = direct && CaorenCupDamageSources.IsGun(e.Weapon);
        bool knife = direct && IsKnife(e.Weapon);
        bool thrown = direct && e.Weapon is "hegrenade" or "inferno" or "molotov" or "incgrenade" or "flashbang" or "decoy";
        int source = gun ? 0 : knife ? 1 : thrown ? 2 : damageCard.Length > 0 ? 3 : -1;
        if (source >= 0) actor.Victims[source].Add(target);
        _lastChicken = !alive && damageCard == ReferenceBuffs.ChickenCharge ? id : null;
        if (actor.Duress > 0 && !actor.ClutchBroken) actor.ClutchVictims.Add(target);
        if (actor.LastKiller == target && now - actor.DiedAt <= .3f) _match.Combat(id, "mutualKill");
        dead.LastKiller = id;
        dead.DiedAt = now;
        dead.KilledBy[id] = dead.KilledBy.GetValueOrDefault(id) + 1;
        if (dead.KilledBy[id] > 1) _match.MaxCombat(target, "sameKiller", dead.KilledBy[id]);
        if (_revenge.GetValueOrDefault((target, id)) == 2 && actor.Revived >= 0)
            _match.Combat(id, "revengeLoop");
        _revenge[(id, target)] = _revenge.ContainsKey((target, id)) && actor.Revived >= 0 ? 2 : 1;
        if (direct) _match.Combat(id, "directKills");
        if (dead.BlindUntil > now && dead.FlashOwner is { } helper && helper != id &&
            _battle.GetValueOrDefault(helper)?.Team == killer!.TeamNum) _match.Combat(helper, "flashAssists");
        Earliest(id, "firstKillMs", now - _battleStart);
        if (alive)
        {
            _match.MaxCombat(id, "spree", ++actor.Spree);
            var pawn = killer!.PlayerPawn.Value!;
            actor.OneHpKills = pawn.Health == 1 ? actor.OneHpKills + 1 : 0;
            _match.MaxCombat(id, "oneHpSpree", actor.OneHpKills);
            if (BattleRules.Critical(pawn.Health, pawn.MaxHealth, _shields.TryGetValue(id, out var shield) ? shield.Shield.Remaining : 0,
                ReviveProtected(killer) || Passive(killer).Insurance.Blocks(_match.Round, now))) _match.Combat(id, "lowKills");
            if (actor.Revived >= 0)
            {
                _match.Combat(id, "reviveKills");
                _match.Combat(id, "assistedKills", card: ReferenceBuffs.Respawn);
            }
            if (PartnersBoosted(id))
            {
                _match.Combat(id, "partnerKills");
                _match.Combat(id, "assistedKills", card: RandomCatalog.BestPartners);
            }
            if (ReferenceOverdrivePhase(killer!) > 0)
                _match.Combat(id, "assistedKills", card: ReferenceBuffs.Overdrive);
            if ((gun || knife) && now >= actor.ForcedUntil && pawn.AbsVelocity.Length2D() >= 500)
                _match.Combat(id, "fastKills");
            if (actor.AmbushTarget == target && now <= actor.AmbushUntil && direct)
            {
                _match.Combat(id, "ninjaKills");
                _match.Combat(id, "assistedKills", card: ReferenceBuffs.Shadow);
                actor.AmbushTarget = null;
            }
            if (actor.RocketFlight) _match.Combat(id, "assistedKills", card: ReferenceBuffs.Rocket);
            if (actor.Saved) _match.Combat(id, "assistedKills", card: "death_insurance");
            if (actor.Dash >= 0 && now - actor.Dash <= 2) _match.Combat(id, "assistedKills", card: RandomCatalog.QuickDash);
        }
        else _match.Combat(id, "posthumous");
        if (gun)
        {
            actor.AnyGunDamage = true;
            _match.Combat(id, "gunKills");
            if (e.Headshot) _match.Combat(id, "headKills");
            if (hit?.Group is 6 or 7)
            {
                _match.Combat(id, "legKills");
                if (_match.Level(id, ReferenceBuffs.LegHit) > 0) _match.Combat(id, "assistedKills", card: ReferenceBuffs.LegHit);
            }
            if (hit?.Airborne == true && IsSniper(e.Weapon))
            {
                _match.Combat(id, "airSniper");
                if (_match.Level(id, RandomCatalog.Sniper) > 0) _match.Combat(id, "assistedKills", card: RandomCatalog.Sniper);
            }
            if (hit != null)
            {
                hit.Killed = true;
                _match.MaxCombat(id, "shotPeak", hit.Theoretical);
                CountShotHit(id, target, hit);
            }
        }
        if (knife)
        {
            _match.Combat(id, "knifeKills");
            if (_match.Level(id, RandomCatalog.OldEra) > 0)
                _match.Combat(id, "assistedKills", card: RandomCatalog.OldEra);
        }
        _match.MaxCombat(id, "scratch", actor.Shots.GetValueOrDefault(target).Count);
        if (damageCard != "")
        {
            _match.Combat(id, "cardKills", card: damageCard);
            switch (damageCard)
            {
                case ReferenceBuffs.ChickenCharge:
                    _match.Combat(id, "chickenKills");
                    _match.MaxCombat(id, "chickenPeak", ++actor.ChickenKills);
                    break;
                case "soft_landing":
                    _match.Combat(id, "landingKills");
                    _match.MaxCombat(id, "landingPeak", ++actor.LandingKills);
                    break;
                case RandomCatalog.BlackHole: _match.MaxCombat(id, "holePeak", ++actor.HoleKills); break;
                case RandomCatalog.Ghost when actor.LastKiller == target: _match.Combat(id, "ghostRevenge"); break;
                case "battering_ram": _match.Combat(id, "ramKills"); break;
            }
        }
        Clutch();
    }

    private void Earliest(string id, string key, float elapsed)
    {
        int value = Ms(elapsed);
        long old = _match.Stat(id, key);
        if (old == 0 || value < old) _match.Tally(id, key, value - old);
    }
}
