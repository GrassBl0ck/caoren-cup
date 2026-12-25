using System.Runtime.InteropServices;
using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Memory;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Gamemodes.Random;

public sealed partial class CaorenCupRandomPlugin
{
    private sealed record ManualHe(CHandle<CHEGrenadeProjectile> Handle, string Owner, int Round, long Generation)
    {
        public bool Tried { get; set; }
    }
    private readonly Dictionary<uint, ManualHe> _manualHe = new();

    private void TrackManualHe(CEntityInstance entity)
    {
        if (entity.DesignerName != "hegrenade_projectile") return;
        var handle = new CHandle<CHEGrenadeProjectile>(entity.EntityHandle.Raw);
        var round = _match.RoundId;
        Server.NextFrame(() =>
        {
            var he = handle.Value;
            if (!IsRunning || !_match.RoundOpen || _match.RoundId != round || he is not { IsValid: true }) return;
            if (_generatedProjectiles.TryGetValue(handle.Raw, out var generated))
            {
                if (generated.Card != ReferenceBuffs.GrenadeSplit) return;
            }
            else BindBloodGrenade(he);
            var owner = Controller(he.Thrower.Value);
            if (!Participant(owner) || _match.Level(Id(owner!), "bounce_missile") == 0) return;
            _manualHe[handle.Raw] = new(handle, Id(owner!), _match.Round, _match.Usage(Id(owner!), "bounce_missile").Generation);
        });
    }

    private void TickBounces()
    {
        if (!IsRunning || !_match.RoundOpen) return;
        foreach (var pair in _manualHe.ToArray())
        {
            var item = pair.Value;
            var he = item.Handle.Value;
            if (he is not { IsValid: true } || item.Round != _match.Round)
            { _manualHe.Remove(pair.Key); continue; }
            if (item.Tried || he.Bounces == 0) continue;
            item.Tried = true;
            var owner = Utilities.GetPlayers().FirstOrDefault(player => Participant(player) && Id(player) == item.Owner);
            if (owner is null || _match.Usage(item.Owner, "bounce_missile").Generation != item.Generation || he.AbsOrigin is not { } origin) continue;
            var target = Utilities.GetPlayers().Where(Participant).Where(player => player.PawnIsAlive && Enemy(owner, player))
                .Select(player => (Player: player, Distance: Distance(origin, player.PlayerPawn.Value!.AbsOrigin)))
                .Where(candidate => candidate.Distance <= 472.4f && ProjectileCanSee(he, candidate.Player.PlayerPawn.Value!))
                .OrderBy(candidate => candidate.Distance).FirstOrDefault().Player;
            if (target?.PlayerPawn.Value?.AbsOrigin is not { } position) continue;
            var velocity = he.AbsVelocity;
            var speed = MathF.Sqrt(velocity.X * velocity.X + velocity.Y * velocity.Y + velocity.Z * velocity.Z);
            var direction = new Vector(position.X - origin.X, position.Y - origin.Y, position.Z + 36 - origin.Z);
            var length = MathF.Sqrt(direction.X * direction.X + direction.Y * direction.Y + direction.Z * direction.Z);
            if (speed < 1 || length < 1) continue;
            if (Effect(item.Owner, "bounce_missile", 2, 0, () =>
            {
                he.Teleport(null, null, new Vector(direction.X / length * speed, direction.Y / length * speed, direction.Z / length * speed));
                return true;
            }))
                RecordCardFact(item.Owner, "bounce_missile", "redirects");
        }
    }

    private static bool ProjectileCanSee(CBaseEntity projectile, CCSPlayerPawn target)
    {
        if (projectile.AbsOrigin is not { } a || target.AbsOrigin is not { } b) return false;
        var end = new Vector(b.X, b.Y, b.Z + 36);
        var trace = Trace.TraceEndShape(a, end, projectile);
        return !trace.IsAllSolid && (trace.Fraction >= 0.98f || trace.HitEntity()?.EntityHandle.Raw == target.EntityHandle.Raw) &&
            !CaorenCupSmokeCoverage.Obscures(a, end);
    }

    private static bool MoveSafely(CCSPlayerPawn pawn, Vector direction, float maximum, bool limitDrop)
    {
        if (pawn.AbsOrigin is not { } origin) return false;
        var length = MathF.Sqrt(direction.X * direction.X + direction.Y * direction.Y);
        if (length < 0.001f || maximum <= 0) return false;
        var destination = new Vector(origin.X + direction.X / length * maximum,
            origin.Y + direction.Y / length * maximum, origin.Z);
        // Lift the sweep clear of the supporting floor; keep the actual destination on the floor.
        var start = new Vector(origin.X, origin.Y, origin.Z + 1);
        var finish = new Vector(destination.X, destination.Y, destination.Z + 1);
        var trace = Trace.TraceHullShape(start, finish, pawn.Collision.Mins, pawn.Collision.Maxs, pawn);
        if (trace.IsAllSolid || trace.Fraction <= 0) return false;
        var fraction = trace.Fraction >= 1 ? 1 : Math.Max(0, trace.Fraction - 0.01f);
        var end = new Vector(origin.X + (destination.X - origin.X) * fraction,
            origin.Y + (destination.Y - origin.Y) * fraction, origin.Z);
        if (Distance(origin, end) < 1) return false;
        if (limitDrop)
        {
            var step = ConVar<float>.Find("sv_stepsize")?.Value ?? 18;
            var ground = Trace.TraceHullShape(new(end.X, end.Y, end.Z + 1), new(end.X, end.Y, end.Z - step),
                new(-15, -15, 0), new(15, 15, 2), pawn);
            if (ground.IsAllSolid || ground.Fraction >= 1) return false;
        }
        pawn.Teleport(end, null, null);
        return true;
    }

    private void KineticHit(CCSPlayerController attacker, CCSPlayerController victim)
    {
        if (_match.Level(Id(attacker), "kinetic_hit") == 0) return;
        var pawn = victim.PlayerPawn.Value!;
        if ((pawn.Flags & (uint)PlayerFlags.FL_ONGROUND) == 0 || pawn.AbsOrigin is not { } b ||
            attacker.PlayerPawn.Value?.AbsOrigin is not { } a) return;
        var length = MathF.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
        if (length < .001f) return;
        var direction = new Vector((b.X - a.X) / length, (b.Y - a.Y) / length, 0);
        Effect(Id(attacker), "kinetic_hit", 3, 5, () =>
        {
            var before = BeforePush(Id(attacker), pawn);
            if (!PushKinetic(pawn, direction, 160, out var hit)) return false;
            AfterPush(before, pawn, "kinetic_hit");
            if (hit is { IsValid: true, DesignerName: "player" } &&
                Controller(hit.As<CCSPlayerPawn>()) is { IsValid: true, PawnIsAlive: true } secondary &&
                Enemy(attacker, secondary) && secondary.Slot != victim.Slot &&
                secondary.PlayerPawn.Value is { IsValid: true } other)
            {
                var relay = BeforePush(Id(attacker), other);
                if (PushKinetic(other, direction, 80, out _)) AfterPush(relay, other, "kinetic_hit");
            }
            return true;
        });
    }

    // Test the path, not just the endpoint. A short gap can have solid ground on
    // both sides; stop at the last supported point rather than crossing the gap.
    private static bool PushKinetic(CCSPlayerPawn pawn, Vector direction, float maximum, out CEntityInstance? hit)
    {
        hit = null;
        if (pawn.AbsOrigin is not { } origin) return false;
        var start = new Vector(origin.X, origin.Y, origin.Z + 1);
        var end = new Vector(origin.X + direction.X * maximum, origin.Y + direction.Y * maximum, start.Z);
        var sweep = Trace.TraceHullShape(start, end, pawn.Collision.Mins, pawn.Collision.Maxs, pawn);
        if (sweep.IsAllSolid || sweep.Fraction <= 0) return false;
        var travel = sweep.Fraction >= 1 ? maximum : maximum * sweep.Fraction - 1;
        if (travel < 1) return false;
        var step = ConVar<float>.Find("sv_stepsize")?.Value ?? 18;
        var supported = 0f;
        for (float distance = Math.Min(16, travel); ; distance = Math.Min(distance + 16, travel))
        {
            var x = origin.X + direction.X * distance;
            var y = origin.Y + direction.Y * distance;
            var ground = Trace.TraceHullShape(new(x, y, origin.Z + 1), new(x, y, origin.Z - step),
                new(-10, -10, 0), new(10, 10, 2), pawn);
            if (ground.IsAllSolid || ground.Fraction >= 1 || ground.Normal.Z < 0.7f) break;
            supported = distance;
            if (distance >= travel)
            {
                if (sweep.Fraction < 1) hit = sweep.HitEntity();
                break;
            }
        }
        if (supported == 0) return false;
        var target = new Vector(origin.X + direction.X * supported, origin.Y + direction.Y * supported, origin.Z);
        pawn.Teleport(target, null, null);
        return RandomVisualRules.Arrived(Distance(target, pawn.AbsOrigin));
    }

    private void Ram(CCSPlayerController player, PassiveState state, bool knife, double now)
    {
        var pawn = player.PlayerPawn.Value!;
        var forward = (player.Buttons & PlayerButtons.Forward) != 0;
        var moving = pawn.AbsVelocity.X * pawn.AbsVelocity.X + pawn.AbsVelocity.Y * pawn.AbsVelocity.Y > 100;
        if (!knife || !forward || !moving || _match.Level(Id(player), "battering_ram") == 0)
        {
            state.ForwardSince = 0;
            state.RunSamples.Clear();
            return;
        }
        if (state.ForwardSince == 0) state.ForwardSince = now;
        // Sample velocity, never teleport displacement from dash, swap or pearl.
        state.RunSamples.Enqueue((now, pawn.AbsVelocity.Length2D()));
        while (state.RunSamples.TryPeek(out var sample) && now - sample.At > .3)
            state.RunSamples.Dequeue();
        if (!RandomVisualRules.RamReady(now, state.ForwardSince, _match.Usage(Id(player), "battering_ram")) ||
            pawn.AbsOrigin is not { } origin) return;
        var target = Utilities.GetPlayers().Where(Participant).Where(other => other.PawnIsAlive && Enemy(player, other))
            .Select(other => (Player: other, Distance: Distance(origin, other.PlayerPawn.Value!.AbsOrigin)))
            .Where(item => item.Distance <= 59.1f && Visible(pawn, item.Player.PlayerPawn.Value!))
            .OrderBy(item => item.Distance).FirstOrDefault().Player;
        if (target?.PlayerPawn.Value is not { } targetPawn || targetPawn.AbsOrigin is not { } targetOrigin) return;
        if (Effect(Id(player), "battering_ram", 2, 8, () =>
            {
                DealBuffDamage(player, targetPawn, MotionRules.RamDamage(state.RunSamples.Average(s => s.Speed)), card: "battering_ram");
                if (target.PawnIsAlive)
                {
                    var before = BeforePush(Id(player), targetPawn);
                    if (MoveSafely(targetPawn, new(targetOrigin.X - origin.X, targetOrigin.Y - origin.Y, 0), 120, false))
                        AfterPush(before, targetPawn, "battering_ram");
                }
                return true;
            })) state.ForwardSince = 0;
    }

    // The post hook knows actual HP lost before any emergency recovery.
    private readonly Dictionary<nint, int> _smokeDamageLevels = [];

    private void DealBuffDamage(CCSPlayerController attacker, CCSPlayerPawn victim, int amount, bool includeTeam = false,
        int smokeLevel = 0, string card = "", bool manual = false)
    {
        bool previousTest = _battleTesting;
        var infoSize = Schema.GetClassSize("CTakeDamageInfo");
        var resultSize = Schema.GetClassSize("CTakeDamageResult");
        var infoMemory = Marshal.AllocHGlobal(infoSize);
        var resultMemory = Marshal.AllocHGlobal(resultSize);
        try
        {
            Marshal.Copy(new byte[infoSize], 0, infoMemory, infoSize);
            Marshal.Copy(new byte[resultSize], 0, resultMemory, resultSize);
            var damage = new CTakeDamageInfo(infoMemory);
            var result = new CTakeDamageResult(resultMemory);
            // On servers without friendly fire only this explicit team-hitting effect uses self
            // attribution for allied targets. The script-origin marker still excludes kill rewards.
            var ownTeam = includeTeam && Controller(victim) is { } teammate && teammate.TeamNum == attacker.TeamNum;
            var sourcePawn = ownTeam && ConVar<bool>.Find("mp_friendlyfire")?.Value == false
                ? victim.EntityHandle.Raw : attacker.PlayerPawn.Value is { IsValid: true }
                    ? attacker.PlayerPawn.Raw : attacker.EntityHandle.Raw;
            damage.Attacker.Raw = sourcePawn;
            damage.Inflictor.Raw = sourcePawn;
            damage.Damage = amount;
            damage.BitsDamageType = DamageTypes_t.DMG_GENERIC;
            Schema.SetSchemaValue(resultMemory, "CTakeDamageResult", "m_pOriginatingInfo", infoMemory);
            result.HealthBefore = victim.Health;
            result.HealthLost = result.TotalledHealthLost = amount;
            result.DamageDealt = result.PreModifiedDamage = result.TotalledDamageDealt = amount;
            _battleTesting |= manual;
            _scriptDamage.Add(infoMemory);
            if (card.Length != 0) _scriptCards[infoMemory] = card;
            if (smokeLevel > 0) _smokeDamageLevels[infoMemory] = smokeLevel;
            VirtualFunctions.CBaseEntity_TakeDamageOld(victim, damage, result);
        }
        finally
        {
            if (smokeLevel > 0) _smokeDamageLevels.Remove(infoMemory);
            _battleTesting = previousTest;
            _scriptDamage.Remove(infoMemory);
            _scriptCards.Remove(infoMemory);
            Marshal.FreeHGlobal(infoMemory);
            Marshal.FreeHGlobal(resultMemory);
        }
    }
}
