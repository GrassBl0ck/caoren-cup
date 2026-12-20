using CaorenCup.Gamemodes.Chaos;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class RecallCleanupTests
{
    [Fact]
    public void Empty_air_skips_projectile_walks_but_still_checks_ground_fire()
    {
        List<string> scans = [];
        ChaosPlugin.ClearRecallEffects(part =>
        {
            Assert.Equal("_projectile", part);
            return false;
        }, scans.Add);
        Assert.Equal(["inferno"], scans);
    }

    [Fact]
    public void Cleanup_keeps_order_and_observes_effects_spawned_by_previous_removals()
    {
        List<string> world = ["unrelated_projectile", "molotov_projectile", "hegrenade_projectile_a",
            "hegrenade_projectile_b", "inferno_initial"];
        List<string> removed = [];
        ChaosPlugin.ClearRecallEffects(part => world.Any(name => name.Contains(part)), group =>
        {
            foreach (var name in world.Where(n => n.Contains(group)).ToArray())
            {
                world.Remove(name);
                removed.Add(name);
                if (name == "hegrenade_projectile_a")
                    world.AddRange(["flashbang_projectile", "hegrenade_projectile_late", "smokegrenade_projectile"]);
                if (name == "flashbang_projectile") world.Add("decoy_projectile");
                if (name == "molotov_projectile") world.Add("inferno_late");
            }
        });
        Assert.Equal(["hegrenade_projectile_a", "hegrenade_projectile_b", "flashbang_projectile",
            "smokegrenade_projectile", "decoy_projectile", "molotov_projectile",
            "inferno_initial", "inferno_late"], removed);
        Assert.Equal(["unrelated_projectile", "hegrenade_projectile_late"], world);
    }
}
