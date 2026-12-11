using CaorenCup.Gamemodes.Deathmatch;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class DeathmatchSpawnTests
{
    [Fact]
    public void Restore_only_replaces_the_purchased_slots_and_keeps_native_spawn_gear()
    {
        DeathmatchPlugin.SpawnWeapon[] native =
        [
            new("weapon_knife_karambit", gear_slot_t.GEAR_SLOT_KNIFE),
            new("weapon_glock", gear_slot_t.GEAR_SLOT_PISTOL)
        ];

        Assert.Null(DeathmatchPlugin.PlanSpawnLoadout(default, native));
        Assert.Null(DeathmatchPlugin.PlanSpawnLoadout(new(null, "weapon_glock"), native));
        Assert.Equal(["weapon_knife", "weapon_glock", "weapon_ak47"],
            Assert.IsType<string[]>(DeathmatchPlugin.PlanSpawnLoadout(new("weapon_ak47", null), native)));
        Assert.Equal(["weapon_knife", "weapon_deagle", "weapon_ak47"],
            Assert.IsType<string[]>(DeathmatchPlugin.PlanSpawnLoadout(new("weapon_ak47", "weapon_deagle"), native)));
    }

    [Fact]
    public void Natural_spawn_keeps_native_weapons_and_purchases_stay_on_their_own_side()
    {
        const ulong player = 17;
        var purchases = new DeathmatchPlugin.PurchasedLoadouts();

        Assert.Equal(default, purchases.ForSpawn(player, CsTeam.Terrorist));
        Assert.Equal(default, purchases.ForSpawn(player, CsTeam.CounterTerrorist));
        Assert.True(purchases.Remember(player, CsTeam.Terrorist, "ak47"));
        Assert.True(purchases.Remember(player, CsTeam.Terrorist, "weapon_tec9"));
        Assert.False(purchases.Remember(player, CsTeam.Terrorist, "weapon_usp_silencer"));
        Assert.False(purchases.Remember(player, CsTeam.Terrorist, "kevlar"));
        Assert.Equal(default, purchases.ForSpawn(player, CsTeam.CounterTerrorist));
        Assert.False(purchases.Remember(player, CsTeam.CounterTerrorist, "weapon_ak47"));
        Assert.True(purchases.Remember(player, CsTeam.CounterTerrorist, "weapon_m4a1_silencer"));
        Assert.True(purchases.Remember(player, CsTeam.CounterTerrorist, "weapon_fiveseven"));
        Assert.Equal(new DeathmatchPlugin.Loadout("weapon_ak47", "weapon_tec9"), purchases.ForSpawn(player, CsTeam.Terrorist));
        Assert.Equal(new DeathmatchPlugin.Loadout("weapon_m4a1_silencer", "weapon_fiveseven"), purchases.ForSpawn(player, CsTeam.CounterTerrorist));
        Assert.Equal(default, purchases.ForSpawn(18, CsTeam.Terrorist));
    }

    [Theory]
    [InlineData("mp_warmup_online_enabled", "0")]
    [InlineData("mp_warmup_offline_enabled", "0")]
    [InlineData("mp_warmuptime_all_players_connected", "0")]
    [InlineData("mp_ignore_round_win_conditions", "1")]
    [InlineData("mp_timelimit", "0")]
    [InlineData("mp_buy_anywhere", "1")]
    [InlineData("mp_buy_allow_grenades", "0")]
    [InlineData("mp_weapons_allow_zeus", "0")]
    [InlineData("mp_free_armor", "2")]
    [InlineData("mp_respawn_on_death_ct", "1")]
    [InlineData("mp_respawn_on_death_t", "1")]
    [InlineData("mp_use_respawn_waves", "0")]
    [InlineData("mp_randomspawn", "1")]
    [InlineData("mp_randomspawn_los", "1")]
    [InlineData("mp_randomspawn_dist", "1")]
    [InlineData("mp_startmoney", "160000")]
    [InlineData("mp_maxmoney", "160000")]
    public void Native_settings_are_scoped_to_the_waiting_mode(string name, string value)
    {
        var setting = Assert.Single(DeathmatchPlugin.Mode.Cvars, cvar => cvar.Name == name);
        Assert.Equal(value, setting.DefaultValue);
        Assert.False(setting.WebEditable);
        Assert.False(setting.GameEditable);
        Assert.True(setting.RestoreOnStop);
    }

    [Theory]
    [InlineData(AcquireMethod.Buy, gear_slot_t.GEAR_SLOT_RIFLE, AcquireResult.Allowed, AcquireResult.Allowed)]
    [InlineData(AcquireMethod.BuyWithCtrl, gear_slot_t.GEAR_SLOT_PISTOL, AcquireResult.Allowed, AcquireResult.Allowed)]
    [InlineData(AcquireMethod.Buy, gear_slot_t.GEAR_SLOT_GRENADES, AcquireResult.Allowed, AcquireResult.NotAllowedByProhibition)]
    [InlineData(AcquireMethod.BuyWithCtrl, null, AcquireResult.Allowed, AcquireResult.NotAllowedByProhibition)]
    [InlineData(AcquireMethod.PickUp, null, AcquireResult.Allowed, AcquireResult.Allowed)]
    [InlineData(AcquireMethod.Buy, gear_slot_t.GEAR_SLOT_RIFLE, AcquireResult.NotAllowedByProhibition, AcquireResult.NotAllowedByProhibition)]
    public void Only_firearms_can_be_purchased_without_overriding_native_denials(
        AcquireMethod method, gear_slot_t? slot, AcquireResult native, AcquireResult expected)
    {
        Assert.Equal(expected, DeathmatchPlugin.ApplyPurchasePolicy(native, method, slot));
    }
}
