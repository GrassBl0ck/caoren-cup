using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Gamemodes.Random;

public sealed partial class CaorenCupRandomPlugin
{
    private sealed record Bleeding(CHandle<CCSPlayerController> Source, uint SourcePawn,
        CHandle<CCSPlayerPawn> Victim, float Next, int Ticks, int Level, int Carry);

    private readonly Dictionary<(uint Source, uint Victim), Bleeding> _referenceBleeding = [];
    private readonly Dictionary<uint, float> _referenceGrenadeDue = [];
    private readonly Dictionary<(uint Source, uint Target), int> _referenceMedicHits = [];

    private bool TryReferenceMedicalHit(CCSPlayerController attacker, CCSPlayerPawn target)
    {
        var level = _match.Level(Id(attacker), ReferenceBuffs.Medic);
        if (level == 0) return false;
        Heal(target, RandomReferenceRules.Tier(level, 15, 20, 25));
        _referenceMedicHits[(attacker.PlayerPawn.Raw, target.EntityHandle.Raw)] = Server.TickCount;
        // A full-health teammate is protected too.
        return true;
    }

    private HookResult OnReferenceMedicTrace(EventBulletImpact e, GameEventInfo info)
    {
        var player = e.Userid;
        if (!IsRunning || !_match.RoundOpen || ConVar.Find("mp_friendlyfire")?.GetPrimitiveValue<bool>() != false ||
            !Participant(player) || player is not { PawnIsAlive: true } ||
            _match.Level(Id(player), ReferenceBuffs.Medic) == 0 ||
            player.PlayerPawn.Value is not { IsValid: true, AbsOrigin: { } at } pawn ||
            pawn.WeaponServices?.ActiveWeapon.Value is not { IsValid: true } weapon ||
            !CaorenCup.Contracts.CaorenCupDamageSources.IsGun(weapon.DesignerName)) return HookResult.Continue;
        var eye = new Vector(at.X, at.Y, at.Z + pawn.ViewOffset.Z);
        var deltaX = e.X - eye.X;
        var deltaY = e.Y - eye.Y;
        var deltaZ = e.Z - eye.Z;
        var offset = 2 / Math.Max(1, MathF.Sqrt(deltaX * deltaX + deltaY * deltaY + deltaZ * deltaZ));
        var trace = Trace.TraceEndShape(eye, new(e.X + deltaX * offset, e.Y + deltaY * offset, e.Z + deltaZ * offset),
            pawn, new TraceOptions { InteractsWith = Masks.Shot });
        if (trace.IsAllSolid || trace.HitEntity() is not { IsValid: true, DesignerName: "player" } hit) return HookResult.Continue;
        var target = hit.As<CCSPlayerPawn>();
        if (Controller(target) is not { PawnIsAlive: true } teammate || teammate.Slot == player.Slot || teammate.TeamNum != player.TeamNum)
            return HookResult.Continue;
        var tick = Server.TickCount;
        var round = _match.Round;
        var pair = (Source: player.PlayerPawn.Raw, Target: target.EntityHandle.Raw);
        Server.NextWorldUpdate(() =>
        {
            if (!IsRunning || !_match.RoundOpen || _match.Round != round || !player.IsValid || !player.PawnIsAlive ||
                player.PlayerPawn.Raw != pair.Source || !teammate.IsValid || !teammate.PawnIsAlive ||
                teammate.PlayerPawn.Raw != pair.Target || teammate.TeamNum != player.TeamNum ||
                _referenceMedicHits.GetValueOrDefault(pair, int.MinValue) >= tick) return;
            TryReferenceMedicalHit(player, target);
        });
        return HookResult.Continue;
    }

    private bool ApplyReferenceKillHeal(CCSPlayerController killer)
    {
        if (!killer.PawnIsAlive || killer.PlayerPawn.Value is not { IsValid: true } pawn) return false;
        var amount = RandomReferenceRules.KillHealAmount(_match.Level(Id(killer), ReferenceBuffs.KillHeal));
        return amount > 0 && Heal(pawn, amount) > 0;
    }

    private bool ApplyReferenceDeathHeal(CCSPlayerController dead)
    {
        var id = Id(dead);
        var amount = RandomReferenceRules.Tier(_match.Level(id, ReferenceBuffs.DeathHeal), 50, 75, 100);
        if (amount == 0) return false;
        return Effect(id, ReferenceBuffs.DeathHeal, 1, 0, () =>
        {
            var restored = 0;
            foreach (var teammate in Utilities.GetPlayers().Where(Participant))
                if (teammate.Slot != dead.Slot && teammate.TeamNum == dead.TeamNum &&
                    teammate.PawnIsAlive && teammate.PlayerPawn.Value is { IsValid: true } pawn)
                    restored += Heal(pawn, amount);
            return restored > 0;
        });
    }

    private bool ApplyReferenceBleed(CCSPlayerController attacker, CCSPlayerPawn victim)
    {
        var level = _match.Level(Id(attacker), ReferenceBuffs.Bleed);
        if (level == 0 || !attacker.PawnIsAlive || victim.Health <= 0) return false;
        var key = (attacker.PlayerPawn.Raw, victim.EntityHandle.Raw);
        // Refresh duration without postponing the next tick during a burst.
        var existing = _referenceBleeding.GetValueOrDefault(key);
        var next = existing?.Next ?? Server.CurrentTime + 1;
        _referenceBleeding[key] = new(new(attacker.EntityHandle.Raw), attacker.PlayerPawn.Raw,
            new(victim.EntityHandle.Raw), next, RandomReferenceRules.BleedTicks, level, existing?.Carry ?? 0);
        SyncBleed(victim.EntityHandle.Raw);
        return true;
    }

    private void TickReferenceBleed(float now)
    {
        foreach (var (key, bleed) in _referenceBleeding.ToArray())
        {
            if (bleed.Source.Value is not { IsValid: true, PawnIsAlive: true } source ||
                source.PlayerPawn.Raw != bleed.SourcePawn || bleed.Victim.Value is not { IsValid: true, Health: > 0 } pawn ||
                Controller(pawn) is not { } victim || !Enemy(source, victim) ||
                _match.Level(Id(source), ReferenceBuffs.Bleed) == 0)
            {
                _referenceBleeding.Remove(key);
                SyncBleed(key.Victim);
                continue;
            }
            if (now < bleed.Next) continue;
            var (damage, carry) = RandomReferenceRules.BleedPulse(bleed.Level, pawn.MaxHealth, bleed.Carry);
            if (bleed.Ticks == 1) _referenceBleeding.Remove(key);
            else _referenceBleeding[key] = bleed with { Next = now + 1, Ticks = bleed.Ticks - 1, Carry = carry };
            if (damage > 0) DealBuffDamage(source, pawn, damage);
            SyncBleed(key.Victim);
        }
    }

    private bool ApplyReferenceTimedGrenade(CCSPlayerController player) =>
        _match.Level(Id(player), ReferenceBuffs.TimedGrenade) > 0 &&
        TryGiveRandomGrenade(player, "weapon_hegrenade");

    private void TickReferenceGrenade(CCSPlayerController player, float now)
    {
        if (_match.Level(Id(player), ReferenceBuffs.TimedGrenade) == 0) return;
        var pawn = player.PlayerPawn.Raw;
        if (!_referenceGrenadeDue.TryGetValue(pawn, out var due))
        {
            _referenceGrenadeDue[pawn] = now + 10;
            return;
        }
        if (now < due) return;
        _referenceGrenadeDue[pawn] = now + 10;
        ApplyReferenceTimedGrenade(player);
    }

    private HookResult OnReferenceBlindPre(EventPlayerBlind flash, GameEventInfo info)
    {
        var player = flash.Userid;
        if (!IsRunning || !_match.RoundOpen || !Participant(player) || player is not { PawnIsAlive: true } ||
            _match.Level(Id(player), ReferenceBuffs.FlashImmune) == 0 ||
            player.PlayerPawn.Value is not { IsValid: true } pawn) return HookResult.Continue;
        var handle = new CHandle<CCSPlayerPawn>(pawn.EntityHandle.Raw);
        var round = _match.Round;
        flash.BlindDuration = 0;
        ClearReferenceNativeFlash(pawn);
        Server.NextWorldUpdate(() =>
        {
            if (!IsRunning || !_match.RoundOpen || _match.Round != round || handle.Value is not { IsValid: true, Health: > 0 } current ||
                Controller(current) is not { } owner || _match.Level(Id(owner), ReferenceBuffs.FlashImmune) == 0) return;
            if (current.FlashDuration > 0) ClearReferenceNativeFlash(current);
        });
        return HookResult.Continue;
    }

    private static void ClearReferenceNativeFlash(CCSPlayerPawn pawn)
    {
        pawn.FlashDuration = 0;
        pawn.FlashMaxAlpha = 0;
        Utilities.SetStateChanged(pawn, "CCSPlayerPawnBase", "m_flFlashDuration");
        Utilities.SetStateChanged(pawn, "CCSPlayerPawnBase", "m_flFlashMaxAlpha");
    }
}
