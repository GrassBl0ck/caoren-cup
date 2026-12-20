using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Features;

internal sealed partial class ClassicScopedPresets
{
    private static IEnumerable<CBasePlayerWeapon> Weapons(CCSPlayerPawn pawn) =>
        pawn.WeaponServices?.MyWeapons.Select(w => w.Value).OfType<CBasePlayerWeapon>().Where(w => w.IsValid)
        ?? Enumerable.Empty<CBasePlayerWeapon>();

    private static void GiveMissing(CCSPlayerController p, CCSPlayerPawn pawn, string name)
    {
        if (!Weapons(pawn).Any(w => w.DesignerName == name)) p.GiveNamedItem(name);
    }

    private static void EquipGun(CCSPlayerController p, CCSPlayerPawn pawn, string name)
    {
        bool Matches(CBasePlayerWeapon w) => name == "weapon_mp5sd"
            ? w.As<CEconEntity>().AttributeManager.Item.ItemDefinitionIndex == 23 : w.DesignerName == name;
        if (Weapons(pawn).Any(Matches)) return;
        var primary = Weapons(pawn).FirstOrDefault(w => (int?)w.As<CCSWeaponBase>().VData?.GearSlot == 0);
        if (p.GiveNamedItem(name) == 0 || !Weapons(pawn).Any(Matches)) return;
        if (primary is { IsValid: true } && Weapons(pawn).Any(w => w.EntityHandle.Raw == primary.EntityHandle.Raw))
            pawn.RemovePlayerItem(primary);
    }

    private void UpdateEquipment(CCSPlayerController p, CCSPlayerPawn pawn, PlayerState s, float now)
    {
        int id = s.Selection.Rule.Id;
        if (id == 8 && !_managedDecoy && !s.SupplyGiven && now >= s.NextDrain)
        {
            s.SupplyGiven = CaorenCupGrenadeSupply.CarryCounts(pawn, "weapon_decoy").PerType > 0
                || CaorenCupGrenadeSupply.TryGive(p, "weapon_decoy");
        }
        if (id != 8 && !s.SupplyGiven)
        {
            s.SupplyGiven = true;
            switch (id)
            {
                case 6: GiveMissing(p, pawn, "weapon_taser"); break;
                case 11:
                    EquipGun(p, pawn, "weapon_mp5sd");
                    CaorenCupGrenadeSupply.TryGive(p, "weapon_smokegrenade");
                    CaorenCupGrenadeSupply.TryGive(p, "weapon_hegrenade");
                    break;
                case 28: EquipGun(p, pawn, "weapon_ssg08"); break;
            }
        }
        if (id == 8 && now >= s.NextDrain)
        {
            s.NextDrain = now + 1;
            if (pawn.Health > 1)
            {
                pawn.Health = Math.Max(1, pawn.Health - 99);
                Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iHealth");
            }
        }
        if (id == 4 && now < s.TaserReadyAt && new CHandle<CBasePlayerWeapon>(s.FiredTaser).Value is { IsValid: true } cooling
            && Weapons(pawn).Any(w => w.EntityHandle.Raw == s.FiredTaser))
        {
            // CS2 may display a cartridge before the weapon is ready. Gate the
            // actual next attack; repeatedly clearing Clip1 fights the engine.
            int readyTick = Server.TickCount + (int)MathF.Ceiling((s.TaserReadyAt - now) / Server.TickInterval);
            if (cooling.NextPrimaryAttackTick < readyTick)
            {
                s.PriorTaserAttackTick ??= cooling.NextPrimaryAttackTick;
                s.WrittenTaserAttackTick = readyTick;
                cooling.NextPrimaryAttackTick = readyTick;
                Utilities.SetStateChanged(cooling, "CBasePlayerWeapon", "m_nNextPrimaryAttackTick");
            }
        }
        if (id is 4 or 6 && s.TaserReadyAt > 0 && now >= s.TaserReadyAt)
        {
            var gun = Weapons(pawn).FirstOrDefault(w => w.EntityHandle.Raw == s.FiredTaser);
            if (gun != null)
            {
                gun.Clip1 = 1;
                gun.NextPrimaryAttackTick = Server.TickCount;
                Utilities.SetStateChanged(gun, "CBasePlayerWeapon", "m_iClip1");
                Utilities.SetStateChanged(gun, "CBasePlayerWeapon", "m_nNextPrimaryAttackTick");
            }
            else if (new CHandle<CBasePlayerWeapon>(s.FiredTaser).Value is not { IsValid: true })
                GiveMissing(p, pawn, "weapon_taser");
            s.TaserReadyAt = 0;
            s.WrittenTaserAttackTick = s.PriorTaserAttackTick = null;
        }
        if (id is not (11 or 13 or 14 or 21 or 28) || pawn.WeaponServices?.ActiveWeapon.Value is not { IsValid: true } active) return;
        var weapon = active.As<CCSWeaponBase>();
        if (weapon.VData is not { } data || (int)data.GearSlot is not (0 or 1)) return;
        if (id is 21 or 28)
        {
            weapon.AccuracyPenalty = 0;
            weapon.IRecoilIndex = 0;
            weapon.FlRecoilIndex = 0;
        }
        if (id is 13 or 14 or 28 && data.MaxClip1 > 0 && active.Clip1 < data.MaxClip1)
        {
            active.Clip1 = data.MaxClip1;
            Utilities.SetStateChanged(active, "CBasePlayerWeapon", "m_iClip1");
        }
        if (id == 11 && active.ReserveAmmo.Length > 0 && active.ReserveAmmo[0] < data.PrimaryReserveAmmoMax)
        {
            active.ReserveAmmo[0] = data.PrimaryReserveAmmoMax;
            Utilities.SetStateChanged(active, "CBasePlayerWeapon", "m_pReserveAmmo");
        }
    }

    private HookResult Fire(EventWeaponFire e, GameEventInfo _)
    {
        if (e.Userid is not { IsValid: true } p || Id(p) is not (4 or 6)
            || e.Weapon is not ("weapon_taser" or "taser") || !_players.TryGetValue(p.EntityHandle.Raw, out var s)
            || p.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value is not { IsValid: true, DesignerName: "weapon_taser" } gun)
            return HookResult.Continue;
        s.FiredTaser = gun.EntityHandle.Raw;
        s.TaserReadyAt = Server.CurrentTime + (s.Selection.Rule.Id == 4 ? 5 : Server.TickInterval);
        return HookResult.Continue;
    }

    private HookResult Thrown(EventGrenadeThrown e, GameEventInfo _)
    {
        if (_managedDecoy || e.Userid is not { IsValid: true } p || Id(p) != 8 || e.Weapon is not ("decoy" or "weapon_decoy"))
            return HookResult.Continue;
        var controller = new CHandle<CCSPlayerController>(p.EntityHandle.Raw);
        var life = p.PlayerPawn.Raw;
        Server.NextFrame(() =>
        {
            if (!_managedDecoy && controller.Value is { IsValid: true, PawnIsAlive: true } current && current.PlayerPawn.Raw == life && Id(current) == 8
                && current.PlayerPawn.Value is { } pawn && CaorenCupGrenadeSupply.CarryCounts(pawn, "weapon_decoy").PerType == 0)
                CaorenCupGrenadeSupply.TryGive(current, "weapon_decoy");
        });
        return HookResult.Continue;
    }
}
