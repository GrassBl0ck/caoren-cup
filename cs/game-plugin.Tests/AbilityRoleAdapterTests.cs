using Caoren.AbilityMode;
using CaotaiCup.Contracts;
using CounterStrikeSharp.API.Modules.Entities.Constants;
using System.Numerics;
using Xunit;

namespace CaotaiCup.GamePlugin.Tests;

public sealed class AbilityRoleAdapterTests
{
    [Fact]
    public void Only_real_rounds_can_award_charge_or_settle_the_round()
    {
        Assert.False(CounterStrikeRoleAdapterRules.CanScore(false, GameModeLifecycleState.Warmup));
        Assert.False(CounterStrikeRoleAdapterRules.CanScore(true, GameModeLifecycleState.Live));
        Assert.False(CounterStrikeRoleAdapterRules.CanScore(false, GameModeLifecycleState.Live,
            (int)RoundEndReason.GameCommencing));
        Assert.True(CounterStrikeRoleAdapterRules.CanScore(false, GameModeLifecycleState.Live));
        // 正式服自行管理比赛阶段，没有本地模式。
        Assert.True(CounterStrikeRoleAdapterRules.CanScore(false, null));
        Assert.False(CounterStrikeRoleAdapterRules.CanScore(true, null));
    }

    [Theory]
    [InlineData("weapon_ak47", RoleDamageKind.Firearm)]
    [InlineData("weapon_knife", RoleDamageKind.Knife)]
    [InlineData("weapon_hegrenade", RoleDamageKind.Grenade)]
    [InlineData("inferno", RoleDamageKind.DamageOverTime)]
    [InlineData("weapon_taser", RoleDamageKind.Other)]
    public void CounterStrike_weapon_names_map_to_role_damage_kinds(string name, RoleDamageKind expected)
    {
        Assert.Equal(expected, CounterStrikeRoleAdapterRules.ClassifyDamage(name));
    }

    [Theory]
    [InlineData("weapon_usp_silencer", "weapon_hkp2000", 61)]
    [InlineData("usp_silencer_off", "weapon_hkp2000", 61)]
    [InlineData("m4a1_silencer", "weapon_m4a1", 60)]
    [InlineData("weapon_m4a1_silencer_off", "weapon_m4a1", 60)]
    [InlineData("weapon_mp5sd", "weapon_mp7", 23)]
    [InlineData("weapon_cz75a", "weapon_p250", 63)]
    [InlineData("revolver", "weapon_deagle", 64)]
    [InlineData("ak47", "weapon_ak47", 7)]
    [InlineData("weapon_hkp2000", "weapon_hkp2000", 32)]
    public void Shot_matches_the_equipped_firearm_variant(string fired, string entity, ushort item)
    {
        Assert.True(CounterStrikeRoleAdapterRules.MatchesFirearm(fired, entity, item));
    }

    [Theory]
    [InlineData("weapon_usp_silencer", "weapon_hkp2000", 32)]
    [InlineData("weapon_m4a1_silencer", "weapon_m4a1", 16)]
    [InlineData("weapon_deagle", "weapon_ak47", 7)]
    [InlineData("weapon_taser", "weapon_taser", 31)]
    [InlineData("weapon_knife", "weapon_knife", 42)]
    [InlineData("hegrenade", "weapon_hegrenade", 44)]
    [InlineData("weapon_c4", "weapon_c4", 49)]
    public void Unrelated_events_and_non_firearms_never_receive_shot_bonuses(string fired, string entity, ushort item)
    {
        Assert.False(CounterStrikeRoleAdapterRules.MatchesFirearm(fired, entity, item));
    }

    [Theory]
    [InlineData(110, 108)]
    [InlineData(101, 101)]
    [InlineData(95, 95)]
    [InlineData(int.MaxValue, int.MaxValue)]
    public void Shot_interval_is_scaled_from_firing_tick_and_never_unlocks_a_blocked_weapon(int engineTick, int expected)
    {
        Assert.Equal(expected, CounterStrikeRoleAdapterRules.ScaleFireDelay(100, engineTick, 1.3));
    }

    [Theory]
    [InlineData(10, 0, 0)]
    [InlineData(5, 8.660254f, 60)]
    [InlineData(-10, 0, 180)]
    public void Front_angle_uses_victim_yaw_and_attacker_position(float attackerX, float attackerY, double expected)
    {
        var angle = CounterStrikeRoleAdapterRules.CalculateFrontAngle(
            Vector2.Zero,
            victimYawDegrees: 0,
            new(attackerX, attackerY));

        Assert.Equal(expected, angle, 2);
    }

    [Fact]
    public void Invalid_or_throwing_entity_is_skipped_without_stopping_global_update()
    {
        var updated = new List<int>();

        var count = CounterStrikeRoleAdapterRules.ApplyValidEntities(
            new[] { 1, 2, 3, 4 },
            item => item != 2,
            item =>
            {
                if (item == 3) throw new InvalidOperationException("entity expired");
                updated.Add(item);
            });

        Assert.Equal(2, count);
        Assert.Equal([1, 4], updated);
    }
}
