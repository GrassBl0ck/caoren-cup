using CaotaiCup.Features;
using CounterStrikeSharp.API.Modules.Utils;
using Xunit;

namespace CaotaiCup.GamePlugin.Tests;

public sealed class SustainBoundaryTests
{
    [Fact]
    public void All_kill_rewards_exclude_unassigned_and_spectators()
    {
        Assert.False(KillHealFeature.MatchesTarget(0, 0));
        Assert.False(KillHealFeature.MatchesTarget(0, 1));
        Assert.True(KillHealFeature.MatchesTarget(0, (int)CsTeam.Terrorist));
        Assert.True(KillHealFeature.MatchesTarget(0, (int)CsTeam.CounterTerrorist));
    }

    [Fact]
    public void Finite_damage_settings_cannot_publish_an_infinite_multiplier_result()
    {
        Assert.Equal(150f, DamageFeature.ScaledDamage(100, 1.5f));
        Assert.Equal(0f, DamageFeature.ScaledDamage(100, 0));
        Assert.Equal(float.MaxValue, DamageFeature.ScaledDamage(100, 1e38f));
    }

    [Fact]
    public void Death_releases_only_the_victims_damage_quota()
    {
        var window = new DamageLossWindow();
        window.Record(11, 0, 15);
        window.Record(11, .2f, 5);
        window.Record(12, .2f, 8);
        Assert.Equal(0, window.Remaining(11, .3f, 20, 1));

        window.Remove(11);
        window.Remove(11);
        Assert.Equal(20, window.Remaining(11, .3f, 20, 1));
        Assert.Equal(12, window.Remaining(12, .3f, 20, 1));
    }
}
