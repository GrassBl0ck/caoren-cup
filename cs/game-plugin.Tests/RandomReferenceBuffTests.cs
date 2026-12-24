using CaorenCup.Gamemodes.Random;
using System.Numerics;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class RandomReferenceBuffTests
{
    [Fact]
    public void Shot_refunds_are_only_queued_for_equipped_effects_and_ignore_reacquired_cards()
    {
        var match = new RandomMatch();
        match.Start();
        match.ObservePlayer(new("p", "p", 2));
        match.BeginRound(1, ["p"]);
        Assert.False(match.CaptureShotRefund("p", true).Any);
        Assert.True(match.DebugChange(new("give", "p", RandomCatalog.PistolMaster)).Success);
        Assert.False(match.CaptureShotRefund("p", false).Any);
        Assert.True(match.CaptureShotRefund("p", true).FreePistol);
        Assert.True(match.DebugChange(new("give", "p", "ammo_coupon")).Success);
        Assert.True(match.DebugChange(new("give", "p", "magazine_repeat")).Success);
        var shot = match.CaptureShotRefund("p", false);
        Assert.True(shot.Any);
        Assert.True(match.StillOwnsRefund("p", "ammo_coupon", shot.AmmoCoupon));
        Assert.True(match.StillOwnsRefund("p", "magazine_repeat", shot.MagazineRepeat));
        match.DebugChange(new("remove", "p", "ammo_coupon"));
        match.DebugChange(new("give", "p", "ammo_coupon"));
        Assert.False(match.StillOwnsRefund("p", "ammo_coupon", shot.AmmoCoupon));
        Assert.True(match.StillOwnsRefund("p", "magazine_repeat", shot.MagazineRepeat));
    }

    [Fact]
    public void Chicken_sites_require_a_path_from_a_known_start_and_room_to_stand()
    {
        var sites = CaorenCupRandomPlugin.ReachableChickenSites(
            [
                new(new(0, 0, 0), new(128, 128, 0), new(64, 64, 0)),
                new(new(128, 0, 0), new(144, 128, 0), new(136, 64, 0)),
                new(new(144, 0, 16), new(272, 128, 16), new(208, 64, 16)),
                new(new(144, 0, 128), new(272, 128, 128), new(208, 64, 128)),
                new(new(600, 0, 0), new(728, 128, 0), new(664, 64, 0))
            ], [new(64, 64, 0)]).ToArray();
        Assert.Equal([new Vector3(64, 64, 0), new Vector3(208, 64, 16)], sites);
    }

    [Fact]
    public void Neutral_chickens_fill_one_deficit_even_with_failed_spawns_and_multiple_holders()
    {
        var candidates = Enumerable.Range(1, 20).Select(i => new Vector3(i * 600, 0, 0)).ToArray();
        var plan = new NeutralChickenPlan(candidates, [Vector3.Zero, new(-600, 0, 0)], 1);
        var attempts = new List<Vector3>();
        bool Spawn(Vector3 point)
        {
            attempts.Add(point);
            return attempts.Count > 2;
        }
        for (int turn = 0; turn < 100; turn++) plan.Step(Spawn);
        Assert.True(plan.Finished);
        Assert.Equal(9, attempts.Count); // 2 native + 1 already killed + 7 successful
        Assert.Equal(attempts.Count, attempts.Distinct().Count());
        Assert.True(new NeutralChickenPlan(candidates, candidates, 0).Finished);
        var nextRound = new NeutralChickenPlan(candidates, [], 0);
        attempts.Clear();
        for (int turn = 0; turn < 100; turn++) nextRound.Step(Spawn);
        Assert.True(nextRound.Finished);
        Assert.Equal(12, attempts.Count);
    }

    [Fact]
    public void Neutral_chicken_sites_spread_before_reusing_close_neighbours()
    {
        var sites = Enumerable.Range(1, 10)
            .SelectMany(i => new[] { new Vector3(i * 1000, 0, 0), new Vector3(i * 1000 + 45, 0, 0) })
            .ToArray();
        var plan = new NeutralChickenPlan(sites, [], 0);
        var clusters = new HashSet<int>();
        for (int turn = 0; turn < 100; turn++) plan.Step(point => clusters.Add((int)point.X / 1000));
        Assert.True(plan.Finished);
        Assert.Equal(10, clusters.Count);
        var blocked = new NeutralChickenPlan(sites, [], 0);
        for (int i = 0; i < 100; i++) blocked.Step(_ => false);
        Assert.True(blocked.Finished);
    }

    [Fact]
    public void Chicken_growth_is_personal_and_caps_at_eight_for_the_whole_match()
    {
        var match = new RandomMatch();
        match.Start();
        match.ObservePlayer(new("owner", "owner", 2));
        match.BeginRound(1, ["owner", "other"]);
        Assert.True(match.DebugChange(new("give", "owner", ReferenceBuffs.ChickenGrowth)).Success);
        Assert.False(match.AddGrowth("other", ReferenceBuffs.ChickenGrowth));
        for (var i = 0; i < 8; i++) Assert.True(match.AddGrowth("owner", ReferenceBuffs.ChickenGrowth));
        match.EndRound(1);
        match.BeginRound(2, ["owner"]);
        Assert.False(match.AddGrowth("owner", ReferenceBuffs.ChickenGrowth));
        Assert.Equal(8, match.Growth("owner", ReferenceBuffs.ChickenGrowth));
    }

    [Fact]
    public void Replacements_keep_the_keys_the_existing_shop_and_admin_use()
    {
        Assert.Equal("猎命回春", RandomCatalog.Find("B-8")!.Name);
        Assert.Equal("field_repair", RandomCatalog.Find("猎命回春")!.Key);
        Assert.Equal("谢幕冲击", RandomCatalog.Find("B-9")!.Name);
        Assert.Equal("death_bombs", RandomCatalog.Find("谢幕冲击")!.Key);
        Assert.Null(RandomCatalog.Find(RandomCatalog.Hardy));
        Assert.Equal("快速突进", RandomCatalog.Find(RandomCatalog.QuickDash)!.Name);
        Assert.Equal("西部对决", RandomCatalog.Find(RandomCatalog.DuelDomain)!.Name);
        Assert.Null(RandomCatalog.Find("long_dash"));
        Assert.Null(RandomCatalog.Find("team_cash_transfer"));
        Assert.Null(RandomCatalog.Find("steal_passive"));
        Assert.Null(RandomCatalog.Find("ssg_only"));
    }

    [Fact]
    public void Cooldown_scales_timer_only_and_does_not_create_active_charges()
    {
        var (dashUses, dashSeconds) = RandomReferenceRules.ActiveUse(RandomCatalog.QuickDash, 3);
        Assert.Equal(int.MaxValue, dashUses);
        Assert.Equal(.25, RandomReferenceRules.ActiveCooldown(dashSeconds, 3), 6);
        Assert.Equal(1.5, RandomReferenceRules.ActiveCooldown(2, 3));
        Assert.Equal(0, RandomReferenceRules.ActiveCooldown(0, 3));
        Assert.Equal((1, 0d), RandomReferenceRules.ActiveUse(ReferenceBuffs.Insight, 2));
        Assert.Equal((1, 0d), RandomReferenceRules.ActiveUse(ReferenceBuffs.Insight, 3));
    }

    [Theory]
    [InlineData(RandomDamageSourceKind.Enemy, true, 2, true)]
    [InlineData(RandomDamageSourceKind.Enemy, true, 1, false)]
    [InlineData(RandomDamageSourceKind.Enemy, false, 2, false)]
    [InlineData(RandomDamageSourceKind.Teammate, true, 2, false)]
    [InlineData(RandomDamageSourceKind.Environment, true, 2, false)]
    public void Helmet_filter_only_stops_enemy_nonhead_original_gun_hits(
        RandomDamageSourceKind source, bool originalGun, int hitGroup, bool blocked)
    {
        Assert.Equal(blocked, RandomReferenceRules.BlocksNonHead(1, source, originalGun, hitGroup));
        Assert.False(RandomReferenceRules.BlocksNonHead(0, source, originalGun, hitGroup));
    }

    [Theory]
    [InlineData(1, 50, 50)]
    [InlineData(2, 100, 100)]
    [InlineData(3, 150, 150)]
    public void Revised_recovery_and_shield_apply_their_level_values(int level, int heal, int capacity)
    {
        Assert.Equal(heal, RandomReferenceRules.KillHealAmount(level));
        Assert.Equal(capacity, RandomReferenceRules.ShieldCapacity(level));
    }

    [Theory]
    [InlineData(1, 100, 18)]
    [InlineData(2, 250, 75)]
    [InlineData(3, 250, 120)]
    [InlineData(1, 50, 9)]
    public void Bleeding_preserves_fractional_health_across_its_six_pulses(int level, int health, int totalDamage)
    {
        var remaining = 0;
        var damage = 0;
        for (var tick = 0; tick < RandomReferenceRules.BleedTicks; tick++)
        {
            var (hit, carry) = RandomReferenceRules.BleedPulse(level, health, remaining);
            damage += hit;
            remaining = carry;
        }
        Assert.Equal(6, RandomReferenceRules.BleedTicks);
        Assert.Equal(totalDamage, damage);
        Assert.Equal((12, 0), RandomReferenceRules.BleedPulse(1, 400, 0));
    }

    [Fact]
    public void Fixed_bonuses_do_not_remove_existing_caps()
    {
        Assert.Equal(250, RandomAttributes.MaxHealth(100, false, 0, hardyLevel: 7, extraHealth: 30));
        Assert.Equal(500, RandomAttributes.MaxHealth(300, true, 5, hardyLevel: 9, extraHealth: 200));
        Assert.Equal(1.5f, RandomReferenceRules.LegMultiplier(1, 6));
        Assert.Equal(2.5f, RandomReferenceRules.LegMultiplier(2, 7));
        Assert.Equal(4f, RandomReferenceRules.LegMultiplier(3, 7));
        Assert.Equal(-.9f, RandomReferenceRules.LegMultiplier(2, 1));
        Assert.Equal(310, RandomAttributes.GunDamage(100, 0, false, 0,
            3 + RandomReferenceRules.LegMultiplier(3, 1)), 3);
        Assert.Equal(30, RandomReferenceRules.ReserveBonus(90, 1));
        Assert.Equal(90, RandomReferenceRules.ReserveBonus(90, 3));
        Assert.Equal(16000, RandomRoundCash.EndBalance(10000, 16000, RandomReferenceRules.Salary(3)));
        Assert.Equal(7750, RandomRoundCash.EndBalance(0, 16000, RandomReferenceRules.Salary(2)));
    }

    [Fact]
    public void Weapon_provenance_survives_the_halftime_side_change()
    {
        Assert.Equal(RandomReferenceRules.LogicalWeaponTeam(2, 12), RandomReferenceRules.LogicalWeaponTeam(3, 13));
        Assert.Equal(RandomReferenceRules.LogicalWeaponTeam(3, 12), RandomReferenceRules.LogicalWeaponTeam(2, 13));
        Assert.NotEqual(RandomReferenceRules.LogicalWeaponTeam(2, 13), RandomReferenceRules.LogicalWeaponTeam(3, 13));
    }

    [Theory]
    [InlineData("inferno", true)]
    [InlineData("molotov_projectile", true)]
    [InlineData("incgrenade_projectile", true)]
    [InlineData("hegrenade_projectile", false)]
    [InlineData("trigger_hurt", false)]
    public void Incendiary_classification_does_not_grant_rocket_boots_fire_immunity(string origin, bool fire)
    {
        Assert.Equal(fire, RandomReferenceRules.IsIncendiary(origin));
        Assert.Equal("火箭靴", RandomCatalog.Find(ReferenceBuffs.Rocket)!.Name);
    }
}
