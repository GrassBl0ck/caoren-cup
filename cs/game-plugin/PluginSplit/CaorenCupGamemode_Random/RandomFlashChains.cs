using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Gamemodes.Random;

public sealed partial class CaorenCupRandomPlugin
{
    private sealed record FlashTarget(CCSPlayerController Player, uint Pawn);
    private sealed class FlashExplosion(int tick, Vector position)
    {
        public readonly int Tick = tick;
        public Vector Position = position;
        public readonly HashSet<string> Seen = [];
        public readonly Dictionary<string, FlashTarget> Targets = new(StringComparer.Ordinal);
    }

    private readonly Dictionary<int, FlashExplosion> _flashExplosions = [];

    private HookResult OnFlashExplosion(EventFlashbangDetonate e, GameEventInfo info)
    {
        if (!IsRunning || !_match.RoundOpen || GeneratedAt(e.Entityid) is not null) return HookResult.Continue;
        var explosion = FlashAt(e.Entityid);
        explosion.Position = new(e.X, e.Y, e.Z);
        return HookResult.Continue;
    }

    private FlashExplosion FlashAt(int index)
    {
        if (_flashExplosions.TryGetValue(index, out var current) && current.Tick == Server.TickCount) return current;
        var position = Utilities.GetEntityFromIndex<CFlashbangProjectile>(index)?.AbsOrigin;
        var explosion = new FlashExplosion(Server.TickCount, position == null ? new(0, 0, 0) :
            new(position.X, position.Y, position.Z));
        _flashExplosions[index] = explosion;
        return explosion;
    }

    private HookResult OnBlind(EventPlayerBlind e, GameEventInfo info)
    {
        var result = ResolveBlind(e);
        if (!_manualProjectiles.Contains(_projectileHandles.GetValueOrDefault(e.Entityid)))
            NoteBlind(e.Attacker, e.Userid, e.BlindDuration);
        return result;
    }

    private HookResult ResolveBlind(EventPlayerBlind e)
    {
        if (!IsRunning || !_match.RoundOpen || e.Userid is not { PawnIsAlive: true } victim ||
            !Participant(victim) || !Enemy(e.Attacker, victim) || GeneratedAt(e.Entityid) is not null ||
            victim.PlayerPawn.Value is not { IsValid: true } pawn) return HookResult.Continue;

        var owner = e.Attacker!;
        var explosion = FlashAt(e.Entityid);
        var targetId = Id(victim);
        if (e.BlindDuration > 0) explosion.Seen.Add(targetId);
        // Test the native duration before any defensive shortening.
        if (e.BlindDuration < 1 || !explosion.Targets.TryAdd(targetId, new(victim, victim.PlayerPawn.Raw)))
            return HookResult.Continue;

        var retaliation = _match.Level(targetId, "flash_retaliation");
        if (retaliation > 0 && owner.PlayerPawn.Value?.AbsOrigin is { } feet)
        {
            var position = new Vector(feet.X, feet.Y, feet.Z + 8);
            int created = 0;
            if (Effect(targetId, "flash_retaliation", 2, 0, () =>
            {
                created = ReturnFlash(victim, pawn, position, retaliation);
                return created > 0;
            }))
            {
                var scaled = e.BlindDuration * RandomOrdnance.FlashScale(retaliation);
                e.BlindDuration = scaled;
                pawn.FlashDuration = scaled;
                pawn.BlindUntilTime = Server.CurrentTime + scaled;
                Utilities.SetStateChanged(pawn, "CCSPlayerPawnBase", "m_flFlashDuration");
                RecordCardFact(targetId, "flash_retaliation", "returnFlashes", created);
            }
        }

        if (explosion.Targets.Count == 1)
        {
            var round = _match.RoundId;
            var handle = new CHandle<CCSPlayerController>(owner.EntityHandle.Raw);
            var ownerPawn = owner.PlayerPawn.Raw;
            Server.NextFrame(() =>
            {
                if (_match.RoundId != round || handle.Value is not { IsValid: true } caster ||
                    caster.PlayerPawn.Raw != ownerPawn) return;
                ResolveFlash(explosion, caster);
            });
        }
        return HookResult.Continue;
    }

    private int ReturnFlash(CCSPlayerController player, CCSPlayerPawn pawn, Vector position, int count)
    {
        int created = 0;
        for (int i = 0; i < count; i++)
            if (CreateReferenceFork(player, pawn, position, new(0, 0, 0), "weapon_flashbang",
                Server.CurrentTime + .6f + i * .8f, "flash_retaliation"))
                created++;
        return created;
    }

    private void ResolveFlash(FlashExplosion explosion, CCSPlayerController owner)
    {
        var id = Id(owner);
        if (owner.PawnIsAlive && _match.Level(id, "flash_to_he") > 0)
        {
            bool given = TryGiveRandomGrenade(owner, "weapon_hegrenade");
            if (Capturing) _match.Combat(id, given ? "supplied" : "lost", card: "flash_to_he");
        }
        if (!_match.TryUse(id, "flash_chain", 1, 0, Server.CurrentTime)) return;
        var first = explosion.Targets.Values.Where(target => Participant(target.Player) &&
            target.Player.PawnIsAlive && target.Player.PlayerPawn.Raw == target.Pawn)
            .OrderBy(target => Distance(explosion.Position, target.Player.PlayerPawn.Value?.AbsOrigin))
            .FirstOrDefault();
        if (first is not null) RelayFlash(owner, first.Player, explosion.Seen, 2);
    }

    private void RelayFlash(CCSPlayerController owner, CCSPlayerController source, HashSet<string> seen, int remaining)
    {
        if (source.PlayerPawn.Value is not { IsValid: true, AbsOrigin: { } at } from) return;
        var target = Utilities.GetPlayers()
            .Where(p => Participant(p) && p.PawnIsAlive && Enemy(owner, p) && !seen.Contains(Id(p)))
            .Where(p => p.PlayerPawn.Value is { IsValid: true } to && Distance(at, to.AbsOrigin) <= 300 && Visible(from, to))
            .MinBy(p => Distance(at, p.PlayerPawn.Value?.AbsOrigin));
        if (target is null) return;

        var pawn = target.PlayerPawn.Raw;
        var round = _match.RoundId;
        var id = Id(owner);
        var generation = _match.Usage(id, "flash_chain").Generation;
        var start = new Vector(at.X, at.Y, at.Z + 48);
        var sourceLife = from.EntityHandle.Raw;
        CaorenCupChat.PrintToChat(target, "闪光接力将在 0.8 秒后抵达，转头或躲进掩体！");
        AddTimer(.8f, () =>
        {
            if (_match.RoundId != round || !Participant(owner) || !_match.StillOwnsRefund(id, "flash_chain", generation) ||
                !Participant(target) || !Enemy(owner, target) || !target.PawnIsAlive || target.PlayerPawn.Raw != pawn ||
                target.PlayerPawn.Value is not { IsValid: true, AbsOrigin: { } feet } to || !seen.Add(Id(target))) return;
            var eye = new Vector(feet.X, feet.Y, feet.Z + to.ViewOffset.Z);
            var ray = Trace.TraceEndShape(eye, start, to);
            if (ray.IsAllSolid || ray.Fraction < .98f && ray.HitEntity()?.EntityHandle.Raw != sourceLife) return;
            float yaw = to.EyeAngles.Y * MathF.PI / 180, pitch = to.EyeAngles.X * MathF.PI / 180;
            float facing = MathF.Cos(pitch) * (MathF.Cos(yaw) * (start.X - eye.X) + MathF.Sin(yaw) * (start.Y - eye.Y))
                - MathF.Sin(pitch) * (start.Z - eye.Z);
            if (facing <= 0) return;
            // Private effect, not an area grenade. Never create a player_blind event or a new chain.
            if (to.BlindUntilTime < Server.CurrentTime + .8f)
            {
                NoteBlind(owner, target, .8f);
                if (Capturing) _match.Combat(id, "controls", card: "flash_chain");
                to.BlindStartTime = Server.CurrentTime;
                to.BlindUntilTime = Server.CurrentTime + .8f;
                to.FlashDuration = .8f;
                to.FlashMaxAlpha = 255;
                Utilities.SetStateChanged(to, "CCSPlayerPawnBase", "m_flFlashDuration");
                Utilities.SetStateChanged(to, "CCSPlayerPawnBase", "m_flFlashMaxAlpha");
            }
            if (remaining > 1) RelayFlash(owner, target, seen, remaining - 1);
        }, CounterStrikeSharp.API.Modules.Timers.TimerFlags.STOP_ON_MAPCHANGE);
    }

    private HookResult OnHeExplosion(EventHegrenadeDetonate e, GameEventInfo info)
    {
        if (!IsRunning || !_match.RoundOpen || !Participant(e.Userid) ||
            GeneratedAt(e.Entityid) is not null) return HookResult.Continue;
        TryClusterHe(e.Userid!, new(e.X, e.Y, e.Z));
        return HookResult.Continue;
    }

    private bool TryClusterHe(CCSPlayerController owner, Vector position) => Effect(Id(owner), "cluster_he", 1, 0, () =>
    {
        if (owner.PlayerPawn.Value is not { IsValid: true } pawn) return false;
        var success = false;
        for (int i = 1; i <= 3; i++)
        {
            var angle = i * MathF.Tau / 3;
            var landing = new Vector(position.X + MathF.Cos(angle) * 48, position.Y + MathF.Sin(angle) * 48, position.Z);
            var trace = Trace.TraceEndShape(position, landing, pawn);
            if (trace.IsAllSolid || trace.Fraction < .99f) landing = new(position.X, position.Y, position.Z);
            var delay = .4f * i;
            if (CreateHe(owner, landing, "cluster_he", delay, .3f, .5f, new(0, 0, 0)) is null) continue;
            WarnArea(landing, 18, delay, System.Drawing.Color.OrangeRed);
            success = true;
        }
        return success;
    });
}
