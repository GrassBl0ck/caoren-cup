using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Gamemodes.Chaos;

public sealed partial class ChaosPlugin
{
    internal readonly record struct ScoutCheck(uint Controller, uint Pawn, int Team, int Due)
    {
        public bool CanReissue(uint controller, uint pawn, int team, bool alive, bool hasScout) =>
            alive && !hasScout && Controller == controller && Pawn == pawn && Team == team;
    }

    private sealed partial class Festival
    {
        // The controller owns an allowance, not the item entity: respawn and recall replace handles.
        private readonly Dictionary<uint, Dictionary<string, int>> allowances = [];
        private readonly Dictionary<uint, int> borrowedGrenades = [];
        private readonly Dictionary<uint, (int Armor, bool Helmet)> originalArmor = [];
        private readonly HashSet<uint> loanGuns = [];

        // The native purchase event fires around the inventory update. Commit the
        // wallet immediately and refresh the purchased slot once the swap is visible.
        public void Purchased(CCSPlayerController p, string purchased)
        {
            if (recall || live || finished || !lives.TryGetValue(p.EntityHandle.Raw, out var life) ||
                p.PlayerPawn.Value is not { IsValid: true } pawn) return;
            life.Money = p.InGameMoneyServices!.Account;
            var type = purchased.Replace("weapon_", "").Replace("item_", "");
            if (type is "kevlar" or "vest" or "assaultsuit" or "vesthelm" or "heavyassaultsuit")
            {
                life.Armor = pawn.ArmorValue;
                life.Helmet = pawn.ItemServices!.As<CCSPlayer_ItemServices>().HasHelmet;
                originalArmor.Remove(p.EntityHandle.Raw);
                return;
            }
            if (type == "defuser") { life.Defuser = true; return; }
            var name = "weapon_" + type;
            if (CaorenCup.Contracts.CaorenCupGrenadeSupply.Types.Contains(name))
            {
                var held = CaorenCup.Contracts.CaorenCupGrenadeSupply.Inventory(pawn);
                var counts = new Dictionary<string, int>(life.Grenades);
                counts[name] = Math.Max(counts.GetValueOrDefault(name), held.GetValueOrDefault(name));
                life.Grenades = counts;
                return;
            }
            var items = pawn.WeaponServices!.MyWeapons.Select(h => h.Value)
                .OfType<CBasePlayerWeapon>().Where(w => w.IsValid && w.OwnerEntity.Raw == pawn.EntityHandle.Raw &&
                    w.DesignerName != "weapon_c4" && !CaorenCup.Contracts.CaorenCupGrenadeSupply.Types.Contains(w.DesignerName))
                .Select(KitName).ToArray();
            if (items.Contains(name)) life.Items = items;
        }

        private void RememberArmor(CCSPlayerController p)
        {
            var pawn = p.PlayerPawn.Value!;
            originalArmor.TryAdd(p.EntityHandle.Raw, (pawn.ArmorValue, pawn.ItemServices!.As<CCSPlayer_ItemServices>().HasHelmet));
        }
        private void ResetAllowance(CCSPlayerController player)
        {
            var key = player.EntityHandle.Raw;
            if (!allowances.TryGetValue(key, out var loan) ||
                player.PlayerPawn.Value?.WeaponServices is not { } weapons) return;
            foreach (var handle in weapons.MyWeapons)
            {
                if (handle.Value is not { IsValid: true } grenade ||
                    loan.GetValueOrDefault(grenade.DesignerName) is not > 0) continue;
                borrowedGrenades[handle.Raw] = loan[grenade.DesignerName];
            }
        }

        public void Spent(CCSPlayerController p, string name)
        {
            if (borrowedGrenades.Count == 0 || p.PlayerPawn.Value?.WeaponServices is not { } weapons) return;
            if (!name.StartsWith("weapon_")) name = "weapon_" + name;
            foreach (var handle in weapons.MyWeapons)
            {
                if (handle.Value?.DesignerName != name || !borrowedGrenades.TryGetValue(handle.Raw, out int count)) continue;
                if (count == 1) borrowedGrenades.Remove(handle.Raw);
                else borrowedGrenades[handle.Raw] = count - 1;
                break;
            }
        }

        private void ReconcileKit(CCSPlayerController player, Life life)
        {
            var pawn = player.PlayerPawn.Value!;
            var missing = life.Items.Where(name => !CaorenCup.Contracts.CaorenCupGrenadeSupply.Types.Contains(name)
                && !(ShotKit && name == "weapon_healthshot")).ToList();
            var kept = new HashSet<string>();
            foreach (var h in pawn.WeaponServices!.MyWeapons.ToArray())
            {
                if (h.Value is not { IsValid: true } item || item.OwnerEntity.Raw != pawn.EntityHandle.Raw ||
                    item.DesignerName == "weapon_c4") continue;
                string name = KitName(item);
                if (life.Grenades.ContainsKey(name)) continue;
                if (missing.Remove(name))
                {
                    kept.Add(name);
                    if (item.As<CCSWeaponBase>().VData is { MaxClip1: > 0 } weapon &&
                        RoundInventory.IsFirearm(item.As<CEconEntity>().AttributeManager.Item.ItemDefinitionIndex))
                    {
                        item.Clip1 = weapon.MaxClip1;
                        if (!item.ReserveAmmo.IsEmpty) item.ReserveAmmo[0] = weapon.PrimaryReserveAmmoMax;
                        Utilities.SetStateChanged(item, "CBasePlayerWeapon", "m_iClip1");
                        Utilities.SetStateChanged(item, "CBasePlayerWeapon", "m_pReserveAmmo");
                    }
                    continue;
                }
                if (ShotKit && name == "weapon_healthshot") continue;
                inventory.RetireWeapon(h.Raw, pawn.EntityHandle.Raw);
            }
            foreach (var name in missing)
                if (!kept.Contains(name)) player.GiveNamedItem(name);
            RestoreGrenades(player, life);
            ResetAllowance(player);
        }

        private void RestrictedKit(CCSPlayerController p)
        {
            var pawn = p.PlayerPawn.Value!;
            if (pawn.WeaponServices is not { } services) return;
            bool knife = false, scout = false;
            foreach (var handle in services.MyWeapons.ToArray())
            {
                if (handle.Value is not { IsValid: true } item || item.OwnerEntity.Raw != pawn.EntityHandle.Raw) continue;
                var name = item.DesignerName;
                if (name.StartsWith("weapon_knife") || name == "weapon_bayonet") { knife = true; continue; }
                if (id == 1 && name == "weapon_ssg08") { scout = true; continue; }
                inventory.RetireWeapon(handle.Raw, pawn.EntityHandle.Raw);
            }
            if (!knife) p.GiveNamedItem("weapon_knife");
            if (id == 1 && !scout) GiveScout(p);
        }

        // A bot can drop every new scout to try to pick up a banned rifle
        // lying at its feet. Only consider weapons actually carried into the
        // draw. Leave map items and weapons that changed hands alone.
        private readonly List<uint> carriedFirearms = [];

        private void TrackScoutReplacements()
        {
            foreach (var player in Players())
            {
                if (player.PlayerPawn.Value?.WeaponServices is not { } weapons) continue;
                foreach (var handle in weapons.MyWeapons)
                {
                    if (handle.Value is not { IsValid: true } item ||
                        item.OwnerEntity.Raw != player.PlayerPawn.Raw) continue;
                    int def = item.As<CEconEntity>().AttributeManager.Item.ItemDefinitionIndex;
                    if (def != 40 && RoundInventory.IsFirearm(def)) carriedFirearms.Add(handle.Raw);
                }
            }
        }

        private void ClearDroppedReplacements()
        {
            foreach (var raw in carriedFirearms)
            {
                if (new CHandle<CBasePlayerWeapon>(raw).Value is { IsValid: true } gun &&
                    gun.OwnerEntity.Raw == uint.MaxValue)
                    inventory.RetireWeapon(raw, uint.MaxValue);
            }
            carriedFirearms.Clear();
        }

        // CS2 can auto-drop the new primary on the tick after a previous
        // primary was dropped. Check once after native weapon swaps settle.
        private readonly Queue<ScoutCheck> scoutChecks = new();

        private void CheckScouts()
        {
            while (scoutChecks.TryPeek(out var check) && Server.TickCount >= check.Due)
            {
                scoutChecks.Dequeue();
                var player = new CHandle<CCSPlayerController>(check.Controller).Value;
                if (player is not { IsValid: true } ||
                    player.PlayerPawn.Value?.WeaponServices is not { } weapons) continue;
                bool hasScout = weapons.MyWeapons.Any(h =>
                    h.Value is { IsValid: true, DesignerName: "weapon_ssg08" } item &&
                    item.OwnerEntity.Raw == check.Pawn);
                if (check.CanReissue(player.EntityHandle.Raw, player.PlayerPawn.Raw,
                        player.TeamNum, player.PawnIsAlive, hasScout))
                    GiveScout(player, verify: false);
            }
        }

        private void GiveScout(CCSPlayerController p, bool verify = true)
        {
            if (verify)
                scoutChecks.Enqueue(new ScoutCheck(p.EntityHandle.Raw, p.PlayerPawn.Raw,
                    p.TeamNum, Server.TickCount + 8));
            var handle = p.GiveNamedItem("weapon_ssg08");
            if (handle != 0) loanGuns.Add(new CBasePlayerWeapon(handle).EntityHandle.Raw);
        }
        private void ReleaseEquipment()
        {
            foreach (var raw in loanGuns) inventory.Loans.Return(raw);
            loanGuns.Clear();
            foreach (var (handle, count) in borrowedGrenades) inventory.Loans.Return(handle, count);
            borrowedGrenades.Clear();
            foreach (var p in Players().Where(p => p.PawnIsAlive))
            {
                var key = p.EntityHandle.Raw;
                var pawn = p.PlayerPawn.Value!;
                if (originalArmor.TryGetValue(key, out var armor))
                {
                    pawn.ArmorValue = id == 12 ? armor.Armor : Math.Min(armor.Armor, pawn.ArmorValue);
                    pawn.ItemServices!.As<CCSPlayer_ItemServices>().HasHelmet = armor.Helmet;
                    Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_ArmorValue");
                    Utilities.SetStateChanged(pawn, "CBasePlayerPawn", "m_pItemServices");
                }
            }
        }
    }
}
