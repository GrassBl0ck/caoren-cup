using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Gamemodes.Random;

public sealed partial class CaorenCupRandomPlugin
{
    private sealed record WeaponProvenance(CHandle<CBasePlayerWeapon> Handle, string Holder, int Team);
    private sealed record ReserveGrant(CHandle<CBasePlayerWeapon> Handle, uint Buyer, int Before);

    private readonly Dictionary<uint, WeaponProvenance> _referenceWeapons = [];
    private readonly Dictionary<uint, ReserveGrant> _referenceReserves = [];

    private void TickReferenceWeapons(CCSPlayerController[] players)
    {
        // Track first actual holders even before anyone selects Scavenger.
        var invalid = _referenceWeapons.Where(pair => pair.Value.Handle.Value is not { IsValid: true })
            .Select(pair => pair.Key).ToArray();
        foreach (var raw in invalid) _referenceWeapons.Remove(raw);
        foreach (var player in players)
        {
            if (player.PlayerPawn.Value?.WeaponServices is not { } weapons) continue;
            foreach (var handle in weapons.MyWeapons)
            {
                if (handle.Value is not { IsValid: true } w || !CaorenCupDamageSources.IsGun(w.DesignerName)) continue;
                var id = Id(player);
                _referenceWeapons.TryAdd(handle.Raw, new(new(handle.Raw), id,
                    RandomReferenceRules.LogicalWeaponTeam(player.TeamNum, _match.Round)));
            }
        }

        if (_referenceReserves.Count == 0) return;
        foreach (var (raw, grant) in _referenceReserves.ToArray())
        {
            if (grant.Handle.Value is not { IsValid: true } weapon)
            {
                _referenceReserves.Remove(raw);
                continue;
            }
            if (weapon.OwnerEntity.Raw == grant.Buyer) continue;
            RemoveReferenceReserve(grant);
            _referenceReserves.Remove(raw);
        }
    }

    private int ReferenceScavengeDamage(CCSPlayerController attacker, CTakeDamageInfo info)
    {
        var id = Id(attacker);
        var level = _match.Level(id, ReferenceBuffs.Scavenge);
        if (level == 0) return 0;
        var weapon = info.Ability.Value is { IsValid: true, DesignerName: var name } entity &&
            CaorenCupDamageSources.IsGun(name) ? entity.EntityHandle.Raw :
            attacker.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Raw ?? 0;
        var team = RandomReferenceRules.LogicalWeaponTeam(attacker.TeamNum, _match.Round);
        return _referenceWeapons.TryGetValue(weapon, out var source) && source.Holder != id && source.Team != team
            ? RandomReferenceRules.Tier(level, 20, 30, 50) : 0;
    }

    private HookResult OnReferencePurchase(EventItemPurchase e, GameEventInfo info)
    {
        var player = e.Userid;
        var name = e.Weapon.StartsWith("weapon_", StringComparison.Ordinal) ? e.Weapon : "weapon_" + e.Weapon;
        if (!IsRunning || !_match.RoundOpen || !Participant(player) || !player!.PawnIsAlive ||
            !CaorenCupDamageSources.IsGun(name) || _match.Level(Id(player), ReferenceBuffs.Reserve) == 0) return HookResult.Continue;
        var pawn = player.PlayerPawn.Raw;
        var round = _match.RoundId;
        var purchaseTime = Server.CurrentTime;
        Server.NextWorldUpdate(() =>
        {
            if (!IsRunning || !_match.RoundOpen || _match.RoundId != round || !player.IsValid || !player.PawnIsAlive ||
                player.PlayerPawn.Raw != pawn || player.PlayerPawn.Value?.WeaponServices is not { } weapons) return;
            var bought = weapons.MyWeapons.Select(handle => handle.Value).OfType<CBasePlayerWeapon>()
                .Where(weapon => weapon.IsValid && weapon.DesignerName == name && weapon.CreateTime >= purchaseTime - 0.12f)
                .OrderByDescending(weapon => weapon.CreateTime).FirstOrDefault();
            if (bought is not null) ApplyReferencePurchaseReserve(player, bought);
        });
        return HookResult.Continue;
    }

    private bool ApplyReferencePurchaseReserve(CCSPlayerController buyer, CBasePlayerWeapon weapon)
    {
        var level = _match.Level(Id(buyer), ReferenceBuffs.Reserve);
        if (level == 0 || weapon.ReserveAmmo.Length == 0 || weapon.OwnerEntity.Raw != buyer.PlayerPawn.Raw ||
            weapon.As<CCSWeaponBase>().VData is not { Handle: not 0 } data || _referenceReserves.ContainsKey(weapon.EntityHandle.Raw))
            return false;
        var before = weapon.ReserveAmmo[0];
        var added = RandomReferenceRules.ReserveBonus(data.PrimaryReserveAmmoMax, level);
        if (added <= 0 || before >= short.MaxValue) return false;
        weapon.ReserveAmmo[0] = Math.Min(short.MaxValue, before + added);
        Utilities.SetStateChanged(weapon, "CBasePlayerWeapon", "m_pReserveAmmo");
        _referenceReserves[weapon.EntityHandle.Raw] = new(new(weapon.EntityHandle.Raw), buyer.PlayerPawn.Raw, before);
        return true;
    }

    private static void RemoveReferenceReserve(ReserveGrant grant)
    {
        if (grant.Handle.Value is not { IsValid: true } weapon ||
            weapon.ReserveAmmo.Length == 0 || weapon.ReserveAmmo[0] <= grant.Before) return;
        weapon.ReserveAmmo[0] = grant.Before;
        Utilities.SetStateChanged(weapon, "CBasePlayerWeapon", "m_pReserveAmmo");
    }

    private void ClearReferenceWeapons()
    {
        foreach (var grant in _referenceReserves.Values) RemoveReferenceReserve(grant);
        _referenceReserves.Clear();
        _referenceWeapons.Clear();
    }

    private bool ApplyReferenceExtraTrajectories(CCSPlayerController shooter, CBasePlayerWeapon weapon)
    {
        var level = _match.Level(Id(shooter), ReferenceBuffs.ExtraTrajectories);
        if (level == 0 || shooter.PlayerPawn.Value is not { IsValid: true, AbsOrigin: { } origin } pawn ||
            _blackHoles.ContainsKey(pawn.EntityHandle.Raw) || OldEra(shooter) ||
            weapon.As<CCSWeaponBase>().VData is not { Handle: not 0, Damage: > 0, Range: > 0 } data) return false;
        var eye = new Vector(origin.X, origin.Y, origin.Z + pawn.ViewOffset.Z);
        var range = Math.Min(4096, data.Range);
        var spread = (pawn.Flags & (uint)PlayerFlags.FL_DUCKING) != 0 ? 3f : 6f;
        var offsets = level == 1 ? new[] { spread } : new[] { -spread, spread };
        var pitch = pawn.EyeAngles.X * MathF.PI / 180;
        var options = new TraceOptions { InteractsWith = Masks.Shot };
        foreach (var offset in offsets)
        {
            if (!shooter.PawnIsAlive || !_match.RoundOpen) break;
            var yaw = (pawn.EyeAngles.Y + offset) * MathF.PI / 180;
            var end = new Vector(eye.X + range * MathF.Cos(pitch) * MathF.Cos(yaw),
                eye.Y + range * MathF.Cos(pitch) * MathF.Sin(yaw), eye.Z - range * MathF.Sin(pitch));
            var trace = Trace.TraceEndShape(eye, end, pawn, options);
            if (trace.IsAllSolid || trace.HitEntity() is not { IsValid: true, DesignerName: "player" } hit ||
                Controller(hit.As<CCSPlayerPawn>()) is not { PawnIsAlive: true } target || !Enemy(shooter, target)) continue;
            var decay = MathF.Pow(Math.Clamp(data.RangeModifier, 0.1f, 1), range * trace.Fraction / 500);
            DealBuffDamage(shooter, hit.As<CCSPlayerPawn>(), Math.Max(1, (int)MathF.Round(data.Damage * 0.35f * decay)), card: ReferenceBuffs.ExtraTrajectories);
        }
        return true;
    }
}
