using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using System.Globalization;

namespace CaorenCup.Gamemodes.Chaos;

internal sealed partial class ArenaRound
{
    private readonly HashSet<uint> loans = [];
    private readonly Dictionary<string, int> wallets = [];
    private bool granting;
    private bool Exclusive => game is not (19 or 27 or 41);
    private static string Identity(CCSPlayerController player) =>
        player.IsBot ? $"bot:{Key(player)}" : player.SteamID.ToString(CultureInfo.InvariantCulture);

    internal override bool Ban(CCSPlayerController player, ushort def)
    {
        if (granting || disposed || !Exclusive || game == 23 && def == 47) return false;
        return def == 49 || RoundInventory.IsFirearm(def) || def is 31 or >= 43 and <= 48 ||
            game is 23 or 28 or 42 && def is 42 or 59 or >= 500 and <= 525;
    }

    private void Spawned(CCSPlayerController p)
    {
        uint seat = Key(p);
        score.Spawn(seat);
        if (!lives.TryGetValue(seat, out var life) || life.Team != p.TeamNum)
        {
            if (life != null) Leave(p);
            lives[seat] = life = new() { Team = p.TeamNum };
        }
        life.Waiting = false;
        life.Equipped = false;
        life.RespawnAt = double.PositiveInfinity;
    }

    private void UpdateLife(CCSPlayerController p)
    {
        uint key = Key(p);
        if (!lives.TryGetValue(key, out var life) || life.Team != p.TeamNum)
        {
            if (life != null) Leave(p);
            lives[key] = life = new() { Team = p.TeamNum };
        }
        if (!Alive(p))
        {
            if (Active && double.IsPositiveInfinity(life.RespawnAt))
            {
                life.RespawnAt = Now + score.Wait;
                life.Waiting = true;
                life.RestoreKit = true;
            }
            if (Active && life.RespawnAt <= Now && Now >= life.RetryAt)
            {
                life.RetryAt = Now + .5;
                p.Respawn();
            }
            return;
        }
        var pawn = p.PlayerPawn.Value!;
        if (life.Waiting && life.Pawn == p.PlayerPawn.Raw && Now < life.RespawnAt) return;
        if (pawn.WeaponServices == null || pawn.ItemServices == null) return;
        if (!life.Equipped || life.Pawn != p.PlayerPawn.Raw)
        {
            Spawned(p);
            RestoreGravity(life);
            ReleaseSize(life);
            life.Pawn = p.PlayerPawn.Raw;
            life.Maximum = Math.Max(pawn.MaxHealth, 1);
            life.Armor = pawn.ArmorValue;
            life.Helmet = pawn.ItemServices.As<CCSPlayer_ItemServices>().HasHelmet;
            life.Speed = pawn.VelocityModifier;
            life.SpeedChanged = false;
            life.Momentum = default;
            life.ShieldUntil = game == 23 ? Now + 3 : 0;
            life.GrenadeDue = 0;
            life.Diving = false;
            life.HoverUntil = life.HoverReady = life.DiveReady = 0;
            life.Pushes = 0;
            life.GroundSince = -1;
            life.NextLaunch = 0;
            life.Buttons = p.Buttons;
            life.LastPusher = 0;
            life.ZeusReady = life.ZeusRetryAt = 0;
            SetBody(p, life, false);
            if (game == 19 && p.InGameMoneyServices is { } cash)
            {
                string id = Identity(p);
                life.Money ??= cash.Account;
                if (!wallets.TryGetValue(id, out int money)) wallets[id] = money = 16000;
                SetMoney(p, money);
            }
            if (Exclusive) EquipRestricted(p, life);
            else if (life.RestoreKit && life.Items.Length > 0) RestoreKit(p, life);
            else life.PendingPurchase = true;
            life.Equipped = true;
            life.RestoreKit = false;
        }
        if (game is (17 or 32 or 33 or 42) && Now >= life.NextWeaponCheck)
            EquipRestricted(p, life);
        if (!Exclusive && life.PendingPurchase)
        {
            life.PendingPurchase = false;
            life.Items = Carried(pawn).Where(item => CaorenCupDamageSources.IsGun(item.DesignerName))
                .Select(WeaponName).Distinct().ToArray();
            if (game == 19 && p.InGameMoneyServices is { } cash)
                wallets[Identity(p)] = cash.Account;
        }
    }

    private static string WeaponName(CBasePlayerWeapon weapon) =>
        weapon.As<CEconEntity>().AttributeManager.Item.ItemDefinitionIndex switch
        {
            23 => "weapon_mp5sd", 60 => "weapon_m4a1_silencer", 61 => "weapon_usp_silencer",
            63 => "weapon_cz75a", 64 => "weapon_revolver", _ => weapon.DesignerName
        };

    private static CBasePlayerWeapon[] Carried(CCSPlayerPawn pawn) =>
        pawn.WeaponServices?.MyWeapons.Select(h => h.Value).OfType<CBasePlayerWeapon>()
            .Where(w => w.IsValid && w.OwnerEntity.Raw == pawn.EntityHandle.Raw).ToArray() ?? [];

    private static bool Knife(string name) => name.Contains("knife", StringComparison.Ordinal) || name == "weapon_bayonet";

    private void EquipRestricted(CCSPlayerController p, Life life)
    {
        if (game == 23) return; // The existing decoy-only loan also finishes grenade redraw.
        life.NextWeaponCheck = Now + .5;
        var pawn = p.PlayerPawn.Value!;
        var gun = game switch
        {
            17 => "weapon_m4a1", 28 => "weapon_taser", 33 => deck.Current,
            42 => "weapon_deagle", _ => null
        };
        bool needKnife = game is 17 or 32 or 33 or 36;
        bool needHe = game == 36 && life.GrenadeDue <= Now;
        foreach (var item in Carried(pawn))
        {
            var name = WeaponName(item);
            if (name == gun) { gun = null; continue; }
            if (needKnife && Knife(name)) { needKnife = false; continue; }
            if (name == "weapon_hegrenade" && game == 36) { needHe = false; continue; }
            if (name == "weapon_healthshot" && game == 33) continue;
            if (name != "weapon_c4") context.Inventory.RetireWeapon(item.EntityHandle.Raw, life.Pawn);
        }
        if (needKnife) Grant(p, "weapon_knife");
        if (gun != null) Grant(p, gun);
        if (needHe) Grant(p, "weapon_hegrenade");
    }

    private void RestoreKit(CCSPlayerController p, Life life)
    {
        var remaining = life.Items.ToHashSet();
        foreach (var weapon in Carried(p.PlayerPawn.Value!))
        {
            if (!CaorenCupDamageSources.IsGun(weapon.DesignerName)) continue;
            if (!remaining.Remove(WeaponName(weapon)))
                context.Inventory.RetireWeapon(weapon.EntityHandle.Raw, life.Pawn);
        }
        foreach (var missing in remaining) Grant(p, missing);
    }

    private void Grant(CCSPlayerController player, string name)
    {
        granting = true;
        try
        {
            var item = player.GiveNamedItem<CCSWeaponBase>(name);
            if (item is not { IsValid: true }) return;
            loans.Add(item.EntityHandle.Raw);
            CaorenCupWeaponAmmo.AddClip(item, CaorenCupWeaponAmmo.Capacity(item));
        }
        finally { granting = false; }
    }

    private static void Health(CCSPlayerPawn pawn, int health)
    {
        pawn.Health = health;
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iHealth");
    }

    private static void SetMoney(CCSPlayerController p, int amount)
    {
        if (p.InGameMoneyServices is not { } wallet) return;
        wallet.Account = amount;
        Utilities.SetStateChanged(p, "CCSPlayerController", "m_pInGameMoneyServices");
    }

    private static void Armor(CCSPlayerPawn pawn, int value, bool helmet)
    {
        pawn.ArmorValue = value;
        if (pawn.ItemServices != null) pawn.ItemServices.As<CCSPlayer_ItemServices>().HasHelmet = helmet;
        Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_ArmorValue");
        Utilities.SetStateChanged(pawn, "CBasePlayerPawn", "m_pItemServices");
    }

    private void SetBody(CCSPlayerController p, Life life, bool king)
    {
        var pawn = p.PlayerPawn.Value!;
        pawn.MaxHealth = game switch
        {
            17 => 180, 19 or 27 => 150, 23 => 1, 41 when king => 500, _ => 100
        };
        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iMaxHealth");
        Health(pawn, pawn.MaxHealth);
        bool full = game is 17 or 19 or 27 or 33 or 41;
        Armor(pawn, full ? 100 : 0, full);
        if ((king || game == 28) && pawn.CBodyComponent?.SceneNode is { } node)
        {
            var original = node.GetSkeletonInstance().Scale;
            if (CaorenCupBodyScale.TryApplyTemporary(pawn, this, original * (king ? 1.3f : .6f)))
                life.Scale = original;
            life.SpeedChanged = true;
            CaorenCupPlayerMovement.SetMultiplier(pawn, king ? .8f : 1.3f);
        }
    }

    private void RestoreBody(CCSPlayerController player, Life life)
    {
        RestoreGravity(life);
        ReleaseSize(life);
        if (player.PlayerPawn.Value is not { IsValid: true } pawn || pawn.EntityHandle.Raw != life.Pawn) return;
        if (life.SpeedChanged) CaorenCupPlayerMovement.SetMultiplier(pawn, life.Speed);
        if (life.Maximum > 0)
        {
            pawn.MaxHealth = life.Maximum;
            Utilities.SetStateChanged(pawn, "CBaseEntity", "m_iMaxHealth");
            if (pawn.Health > life.Maximum) Health(pawn, life.Maximum);
            Armor(pawn, life.Armor, life.Helmet);
        }
    }

    private void ReleaseSize(Life life)
    {
        if (life.Scale is not { } original) return;
        CaorenCupBodyScale.ReleaseTemporary(life.Pawn, this, original, original * (game == 41 ? 1.3f : .6f));
        life.Scale = null;
    }

    private void Restore(CCSPlayerController p, Life life)
    {
        RestoreBody(p, life);
        if (life.Money is { } money) SetMoney(p, money);
    }
}
