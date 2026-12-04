using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Cvars;

namespace CaorenCup.Contracts;

public static class CaorenCupGrenadeSupply
{
    public static readonly string[] Types = ["weapon_hegrenade", "weapon_smokegrenade", "weapon_flashbang",
        "weapon_molotov", "weapon_incgrenade", "weapon_decoy"];

    public static IReadOnlyDictionary<string, int> Inventory(CCSPlayerPawn pawn)
    {
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        var weapons = pawn.WeaponServices;
        if (weapons is null) return result;
        foreach (var handle in weapons.MyWeapons)
        {
            var weapon = handle.Value;
            if (weapon is not { IsValid: true } || !Types.Contains(weapon.DesignerName)) continue;
            var ammoType = weapon.As<CCSWeaponBase>().VData?.PrimaryAmmoType;
            if (ammoType is not { } index || index >= weapons.Ammo.Length) continue;
            result[weapon.DesignerName] = weapons.Ammo[index];
        }
        return result;
    }

    public static bool TryGive(CCSPlayerController player, string weapon)
    {
        if (!player.IsValid || !player.PawnIsAlive || !Types.Contains(weapon) || player.PlayerPawn.Value is not { } pawn)
            return false;
        var limits = CarryLimits(weapon);
        var inventory = Inventory(pawn);
        var count = inventory.GetValueOrDefault(weapon);
        if (count >= limits.PerType || inventory.Values.Sum() >= limits.Total) return false;
        player.GiveNamedItem(weapon);
        return Inventory(pawn).GetValueOrDefault(weapon) > count;
    }

    public static (int Total, int PerType) CarryLimits(string weapon)
    {
        var typeLimit = ConVar.Find(weapon == "weapon_flashbang" ? "ammo_grenade_limit_flashbang" : "ammo_grenade_limit_default")
            ?.GetPrimitiveValue<int>() ?? (weapon == "weapon_flashbang" ? 2 : 1);
        var totalLimit = ConVar.Find("ammo_grenade_limit_total")?.GetPrimitiveValue<int>() ?? 4;
        return (totalLimit, typeLimit);
    }

    public static bool TryGive(CCSPlayerController player, string weapon, int totalLimit, int typeLimit)
    {
        if (!player.IsValid || !player.PawnIsAlive || !Types.Contains(weapon) || player.PlayerPawn.Value is not { } pawn)
            return false;
        return TryGive(player, pawn, weapon, totalLimit, typeLimit);
    }

    public static (int Total, int PerType) CarryCounts(CCSPlayerPawn pawn, string weapon)
    {
        var services = pawn.WeaponServices;
        if (services is null) return default;
        var ammoTypes = new HashSet<int>();
        var total = 0;
        var matching = 0;
        foreach (var handle in services.MyWeapons)
        {
            var item = handle.Value;
            if (item is not { IsValid: true } || !Types.Contains(item.DesignerName) ||
                item.As<CCSWeaponBase>().VData?.PrimaryAmmoType is not { } slot || slot >= services.Ammo.Length) continue;
            var count = services.Ammo[slot];
            if (ammoTypes.Add(slot)) total += count;
            // CS2 uses the same ammo storage for both incendiary variants.
            if (item.DesignerName == weapon || IsIncendiary(item.DesignerName) && IsIncendiary(weapon))
                matching = Math.Max(matching, count);
        }
        return (total, matching);
    }

    private static bool IsIncendiary(string weapon) => weapon is "weapon_molotov" or "weapon_incgrenade";

    private static bool TryGive(CCSPlayerController player, CCSPlayerPawn pawn, string weapon, int totalLimit, int typeLimit)
    {
        var before = CarryCounts(pawn, weapon);
        if (before.PerType >= typeLimit || before.Total >= totalLimit) return false;
        // Giving a duplicate through the engine can silently hit the weapon's stock ammo cap.
        // A carried grenade already has the real networked ammo slot; no duplicate entity is needed.
        if (before.PerType > 0 && pawn.WeaponServices is { } services)
        {
            foreach (var handle in services.MyWeapons)
            {
                if (handle.Value is not { IsValid: true } item ||
                    item.DesignerName != weapon && !(IsIncendiary(item.DesignerName) && IsIncendiary(weapon)) ||
                    item.As<CCSWeaponBase>().VData?.PrimaryAmmoType is not { } slot || slot >= services.Ammo.Length)
                    continue;
                services.Ammo[slot]++;
                Utilities.SetStateChanged(pawn, "CBasePlayerPawn", "m_pWeaponServices");
                return true;
            }
        }
        player.GiveNamedItem(weapon);
        return CarryCounts(pawn, weapon).PerType > before.PerType;
    }
}
