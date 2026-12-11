using CaorenCup.Gamemodes.Random;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class RandomReferenceBuffTests
{
    [Fact]
    public void Replacements_keep_the_keys_the_existing_shop_and_admin_use()
    {
        Assert.Equal("猎命回春", RandomCatalog.Find("B-8")!.Name);
        Assert.Equal("field_repair", RandomCatalog.Find("猎命回春")!.Key);
        Assert.Equal("谢幕冲击", RandomCatalog.Find("B-9")!.Name);
        Assert.Equal("death_bombs", RandomCatalog.Find("谢幕冲击")!.Key);
        Assert.Equal(9, RandomCatalog.Find(RandomCatalog.Hardy)!.MaxLevel);
        Assert.Equal("快速突进", RandomCatalog.Find(RandomCatalog.QuickDash)!.Name);
        Assert.Equal("单挑领域大神", RandomCatalog.Find(RandomCatalog.DuelDomain)!.Name);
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
        Assert.Equal(1.95, RandomReferenceRules.ActiveCooldown(dashSeconds, 3), 6);
        Assert.Equal(1.5, RandomReferenceRules.ActiveCooldown(2, 3));
        Assert.Equal(0, RandomReferenceRules.ActiveCooldown(0, 3));
        Assert.Equal((1, 0d), RandomReferenceRules.ActiveUse(ReferenceBuffs.Insight, 2));
        Assert.Equal((2, 0d), RandomReferenceRules.ActiveUse(ReferenceBuffs.Insight, 3));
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
    [InlineData(1, 30, 0.15f)]
    [InlineData(2, 50, 0.25f)]
    [InlineData(3, 70, 0.40f)]
    public void Revised_recovery_and_armor_apply_their_level_values(int level, int heal, float reduction)
    {
        Assert.Equal(heal, RandomReferenceRules.KillHealAmount(level));
        Assert.Equal(reduction, RandomReferenceRules.StableReduction(level), 5);
    }

    [Theory]
    [InlineData(1, 100, 10)]
    [InlineData(2, 250, 25)]
    [InlineData(3, 250, 50)]
    [InlineData(1, 50, 5)]
    public void Bleeding_preserves_fractional_health_across_its_ten_pulses(int level, int health, int totalDamage)
    {
        var remaining = 0;
        var damage = 0;
        for (var tick = 0; tick < RandomReferenceRules.BleedTicks; tick++)
        {
            var (hit, carry) = RandomReferenceRules.BleedPulse(level, health, remaining);
            damage += hit;
            remaining = carry;
        }
        Assert.Equal(10, RandomReferenceRules.BleedTicks);
        Assert.Equal(totalDamage, damage);
        Assert.Equal((4, 0), RandomReferenceRules.BleedPulse(1, 400, 0));
    }

    [Fact]
    public void Fixed_bonuses_do_not_remove_existing_caps()
    {
        Assert.Equal(250, RandomAttributes.MaxHealth(100, false, 0, hardyLevel: 7, extraHealth: 30));
        Assert.Equal(500, RandomAttributes.MaxHealth(300, true, 5, hardyLevel: 9, extraHealth: 200));
        Assert.Equal(20, RandomReferenceRules.LegDamage(1, 6));
        Assert.Equal(50, RandomReferenceRules.LegDamage(2, 7));
        Assert.Equal(0, RandomReferenceRules.LegDamage(2, 1));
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
    public void Incendiary_immunity_does_not_include_other_damage_origins(string origin, bool immune)
    {
        Assert.Equal(immune, RandomReferenceRules.IsIncendiary(origin));
    }
}
