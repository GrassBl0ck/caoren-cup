using CaorenCup.Gamemodes.Deathmatch;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using Xunit;
using Vector3 = System.Numerics.Vector3;

namespace CaorenCup.GamePlugin.Tests;

public sealed class DeathmatchSpawnTests
{
    private static DeathmatchSpawns.Landing? Clear(Vector3 point) => new(point, 0);

    [Theory]
    [InlineData(2, 800)]
    [InlineData(3, 800)]
    [InlineData(8, 3500)]
    [InlineData(14, 3500)]
    public void Population_changes_the_preferred_band_even_when_others_are_dead(int population, float expected)
    {
        var spawn = DeathmatchSpawns.Choose([new(800, 0, 0), new(3500, 0, 0)], population,
            [new(Vector3.Zero, 64)], null, Clear, (_, _) => true);
        Assert.Equal(expected, spawn?.Position.X);
    }

    [Fact]
    public void Everyone_alive_counts_and_cover_beats_an_exposed_nearby_spawn()
    {
        var spawn = DeathmatchSpawns.Choose([new(900, 0, 0), new(1800, 0, 0), new(3200, 0, 0)], 3,
            [new(Vector3.Zero, 64), new(new(1900, 0, 0), 46)], null, Clear,
            (other, point) => other.EyeHeight == 64 || point.X > 2000);
        Assert.Equal(3200, spawn?.Position.X);
    }

    [Fact]
    public void Solo_player_avoids_previous_area_but_can_reuse_it_when_other_points_are_blocked()
    {
        Vector3[] points = [new(100, 0, 0), new(1000, 0, 0)];
        Assert.Equal(points[1], DeathmatchSpawns.Choose(points, 1, [], Vector3.Zero, Clear, (_, _) => false)?.Position);
        Assert.Equal(points[0], DeathmatchSpawns.Choose(points, 1, [], Vector3.Zero,
            point => point.X > 500 ? null : Clear(point), (_, _) => false)?.Position);
    }

    [Fact]
    public void Open_map_requires_more_distance_and_never_uses_a_blocked_or_crowded_point()
    {
        List<DeathmatchSpawns.Occupant> others = [new(Vector3.Zero, 64)];
        Assert.Null(DeathmatchSpawns.Choose([new(300, 0, 0)], 2, others, null, Clear, (_, _) => true));
        Assert.Null(DeathmatchSpawns.Choose([new(400, 0, 0), new(900, 0, 0)], 2, others, null,
            point => point.X > 500 ? null : Clear(point), (_, _) => false));
        Assert.Equal(900f, DeathmatchSpawns.Choose([new(400, 0, 0), new(900, 0, 0)], 2, others, null,
            Clear, (_, _) => false)?.Position.X);
    }

    [Fact]
    public void Empty_or_invalid_map_leaves_native_spawn_in_place_with_bounded_probes()
    {
        var probes = 0;
        DeathmatchSpawns.Landing? Blocked(Vector3 point)
        {
            probes++;
            return null;
        }
        Assert.Null(DeathmatchSpawns.Choose([], 1, [], null, Blocked, (_, _) => false));
        var points = Enumerable.Range(0, 5000).Select(i => new Vector3(i, 0, 0)).ToArray();
        Assert.Null(DeathmatchSpawns.Choose(points, 1, [], null, Blocked, (_, _) => false));
        Assert.Equal(DeathmatchSpawns.ProbeLimit, probes);
    }

    [Fact]
    public void Reused_buffer_never_exposes_old_or_rejected_points()
    {
        var points = new Vector3[8192];
        Array.Fill(points, new Vector3(900, 0, 0));
        Assert.Throws<InvalidOperationException>(() => DeathmatchSpawns.Choose(points, 2, [], null,
            _ => throw new InvalidOperationException(), (_, _) => true));
        Array.Clear(points);
        List<DeathmatchSpawns.Occupant> others = [new(Vector3.Zero, 64)];
        Assert.Null(DeathmatchSpawns.Choose(points, 2, others, null,
            _ => throw new Exception("No point survived the distance check."), (_, _) => true));
        points[^1] = new(800, 0, 0);
        Assert.Equal(points[^1], DeathmatchSpawns.Choose(points, 2, others, null, Clear, (_, _) => true)?.Position);
    }

    [Fact]
    public void Crowded_adjusted_landing_is_rejected_before_native_sight_traces()
    {
        List<DeathmatchSpawns.Occupant> others = [new(new(3000, 0, 0), 64), new(Vector3.Zero, 64)];
        Assert.Null(DeathmatchSpawns.Choose([new(900, 0, 0)], 2, others, null,
            _ => new(Vector3.Zero, 0), (_, _) => throw new Exception("Unnecessary sight trace.")));
    }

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
