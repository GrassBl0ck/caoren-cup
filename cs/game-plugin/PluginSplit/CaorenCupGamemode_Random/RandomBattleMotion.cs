using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Vec = System.Numerics.Vector3;

namespace CaorenCup.Gamemodes.Random;

public sealed partial class CaorenCupRandomPlugin
{
    private sealed record Delivery(string Source, uint Cast, Vec Before, HashSet<uint>? Inside,
        float Distance = 0, float Time = 0);
    private readonly Dictionary<uint, Delivery> _partialPush = [];
    private readonly HashSet<(uint Target, uint Cast)> _creditedPush = [];

    private Delivery? BeforePush(string source, CCSPlayerPawn target, uint cast = 0)
    {
        if (!Capturing || target.AbsOrigin is not { } location || Controller(target) is not { } actor ||
            !PlayingHuman(actor) || source == Id(actor) || !_battle.TryGetValue(source, out var owner) ||
            actor.TeamNum == owner.Team) return null;
        uint raw = target.EntityHandle.Raw;
        if (!_blackHoles.ContainsKey(raw)) return new(source, cast, World(location), null);
        if (cast != 0 && _partialPush.TryGetValue(raw, out var prior) && prior.Source == source && prior.Cast == cast)
            return prior with { Before = World(location) };
        var inside = new HashSet<uint>();
        foreach (var teammate in Utilities.GetPlayers())
        {
            if (!PlayingHuman(teammate) || teammate.TeamNum != actor.TeamNum || !teammate.PawnIsAlive ||
                teammate.PlayerPawn.Value is not { IsValid: true, AbsOrigin: { } at } pawn || teammate.PlayerPawn.Raw == raw) continue;
            float reach = Math.Clamp(pawn.Collision.Maxs.X + target.Collision.Maxs.X + 6, 16, 72);
            if (Distance(location, at) <= reach && BlackHoleCanTouch(pawn, target)) inside.Add(teammate.PlayerPawn.Raw);
        }
        return new(source, cast, World(location), inside);
    }

    private void AfterPush(Delivery? before, CCSPlayerPawn target, string card)
    {
        if (before == null || !Capturing || _manualCasts.Contains((before.Source, card)) ||
            !target.IsValid || target.AbsOrigin is not { } pos ||
            Controller(target) is not { } victim || !PlayingHuman(victim)) return;
        float moved = Vec.Distance(before.Before, World(pos));
        if (!float.IsFinite(moved) || moved < 1) return;
        string id = Id(victim);
        if (before.Cast == 0 || _creditedPush.Add((target.EntityHandle.Raw, before.Cast)))
        {
            _match.Combat(id, "forced");
            if (card == ReferenceBuffs.Swap) _match.Combat(id, "swappedBy");
            _match.Combat(before.Source, "controls", card: card);
        }
        ActorStats(id).ForcedUntil = Server.CurrentTime + .5f;
        if (before.Inside == null) return;
        var delivery = before with { Distance = before.Distance + moved, Time = Server.CurrentTime };
        if (before.Cast != 0) _partialPush[target.EntityHandle.Raw] = delivery;
        if (delivery.Distance >= 80) _deliveries[target.EntityHandle.Raw] = delivery;
    }

    private void CreditHoleAlly(CCSPlayerController owner, CCSPlayerController target)
    {
        if (!Capturing || !PlayingHuman(owner) || !PlayingHuman(target) || owner.TeamNum != target.TeamNum ||
            _manualCasts.Contains((Id(owner), RandomCatalog.BlackHole))) return;
        _match.Combat(Id(owner), "holeAlly");
        if (_deliveries.TryGetValue(owner.PlayerPawn.Raw, out var delivery) &&
            Server.CurrentTime - delivery.Time <= 3 && delivery.Inside?.Contains(target.PlayerPawn.Raw) == false)
            _match.MaxCombat(delivery.Source, "holeDelivery");
    }

    private void NoteBlind(CCSPlayerController? source, CCSPlayerController? victim, float seconds)
    {
        if (!Capturing || seconds <= 0 || !float.IsFinite(seconds) || !PlayingHuman(victim) ||
            !PlayingHuman(source) || !Enemy(source, victim!)) return;
        var actor = ActorStats(Id(victim!));
        var until = Server.CurrentTime + seconds;
        if (until <= actor.BlindUntil) return;
        actor.BlindUntil = until;
        actor.FlashOwner = Id(source!);
    }

    private void EndFlight(string id, BattleActor actor, float now)
    {
        if (actor.Flight < 0) return;
        float duration = now - actor.Flight;
        if (duration >= 1) _match.Combat(id, "flightMs", Ms(duration));
        actor.Flight = -1;
        actor.RocketFlight = false;
    }

    private void SampleBattle(CCSPlayerController[] players, float now)
    {
        if (!Capturing) return;
        foreach (var actor in _battle.Values) actor.Living = false;
        foreach (var player in players)
        {
            if (!PlayingHuman(player) || player.PlayerPawn.Value is not { IsValid: true, AbsOrigin: { } pos } pawn) continue;
            string id = Id(player);
            ObserveCombatant(player, now);
            var actor = ActorStats(id);
            if (!actor.Living) continue;
            float elapsed = Math.Clamp(now - actor.LastSample, 0, .25f);
            if (actor.BlindUntil > actor.LastSample && elapsed > 0)
                _match.Combat(id, "blindMs", Ms(Math.Min(elapsed, actor.BlindUntil - actor.LastSample)));
            actor.LastSample = now;
            if (pawn.Health != 1) actor.OneHpKills = 0;
            if (actor.Boost >= 0 && ReferenceOverdrivePhase(player) != 1) actor.Boost = -1;
            actor.Seconds += elapsed;
            actor.HighestHealth = Math.Max(actor.HighestHealth, pawn.MaxHealth);
            int speed = (int)MathF.Round(pawn.AbsVelocity.Length2D());
            actor.Fastest = Math.Max(actor.Fastest, speed);
            _match.AdvanceChickenClock(id, elapsed);
            int jumps = _match.ExtraJumpsUsed(id);
            bool powered = _rocketFuel.GetValueOrDefault(id)?.Thrusting == true &&
                !_blackHoles.ContainsKey(player.PlayerPawn.Raw) && _match.Level(id, ReferenceBuffs.Rocket) > 0;
            bool grounded = (pawn.Flags & (uint)PlayerFlags.FL_ONGROUND) != 0;
            if (jumps > actor.LastJumpCount || powered)
            {
                if (jumps > actor.LastJumpCount) _match.Combat(id, "triggers", jumps - actor.LastJumpCount, "extra_jump");
                if (actor.Flight < 0)
                {
                    actor.Flight = now;
                    actor.LaunchZ = pos.Z;
                }
                if (powered && elapsed > 0)
                {
                    actor.RocketFlight = true;
                    _match.Combat(id, "duration", Ms(elapsed), ReferenceBuffs.Rocket);
                }
            }
            if (actor.RocketFlight)
                _match.MaxCombat(id, "height", (int)MathF.Round(pos.Z - actor.LaunchZ), ReferenceBuffs.Rocket);
            actor.LastJumpCount = jumps;
            if (grounded && !powered) EndFlight(id, actor, now);
            if (_match.Level(id, "diagonal_speed") > 0 && speed > 0 && now >= actor.ForcedUntil)
            {
                var keys = player.Buttons;
                bool forward = (keys & PlayerButtons.Forward) != 0 ^ (keys & PlayerButtons.Back) != 0;
                bool side = (keys & PlayerButtons.Moveleft) != 0 ^ (keys & PlayerButtons.Moveright) != 0;
                if (forward && side && elapsed > 0)
                {
                    _match.Combat(id, "duration", Ms(elapsed), "diagonal_speed");
                    _match.MaxCombat(id, "peakSpeed", speed, "diagonal_speed");
                }
            }
        }
        Clutch();
    }
}
