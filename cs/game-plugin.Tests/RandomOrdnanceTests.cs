using CaorenCup.Gamemodes.Random;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class RandomOrdnanceTests
{
    [Theory]
    [InlineData(1, 60)]
    [InlineData(2, 90)]
    [InlineData(3, 120)]
    public void Forks_share_the_original_he_threshold_and_one_cap(int level, int cap)
    {
        Assert.Equal((30, cap), RandomSecondBatchRules.BloodHe(level));
        var hit = new BloodThrow(level);
        Assert.Equal(0, hit.Add(30));
        Assert.Equal(31, hit.Add(1));
        Assert.Equal(0, hit.Add(-10));
        Assert.Equal(cap - 31, hit.Add(500));
        Assert.Equal(0, hit.Add(5));
        const string he = "hegrenade_projectile";
        Assert.True(RandomBatchCombatRules.ReceivesHeBuffs(he, true, ReferenceBuffs.GrenadeSplit));
        Assert.True(RandomBatchCombatRules.ReceivesNuke(he, true, "kill_he"));
        Assert.False(RandomBatchCombatRules.ReceivesHeBuffs(he, true, "kill_he"));
        Assert.False(RandomBatchCombatRules.ReceivesNuke(he, true, "cluster_he"));
        Assert.False(RandomBatchCombatRules.ReceivesNuke(he, true, RandomCatalog.Ghost));
        Assert.False(RandomBatchCombatRules.CanRoot(he, true, 41, "kill_he"));
    }

    [Theory]
    [InlineData(1, 8, 4, 2)]
    [InlineData(2, 14, 7, 5)]
    [InlineData(3, 20, 10, 10)]
    public void Capacity_uses_the_new_total_and_separate_nuke_bonus(int level, int total, int flashes, int other)
    {
        Assert.Equal((total, flashes, Math.Min(10, other + 2)), RandomGrenadeCapacity.ClientLimits(level, 2));
        Assert.Equal((total, other), RandomGrenadeCapacity.Get("weapon_smokegrenade", level, 2));
    }

    [Fact]
    public void Station_quota_shared_but_smoke_counters_independent_and_round_scoped()
    {
        var match = new RandomMatch();
        match.Start();
        foreach (var id in new[] { "a", "b" }) match.ObservePlayer(new(id, id, 2));
        match.BeginRound(1, ["a", "b"]);
        Assert.True(match.DebugChange(new("give", "a", "arsenal")).Success);
        Assert.True(match.DebugChange(new("give", "a", "smoke_supply")).Success);
        Assert.True(match.DebugChange(new("give", "a", "blood_he")).Success);
        Assert.True(match.TryUse("a", "arsenal", 1, 0, 0));
        Assert.False(match.TryUse("b", "arsenal", 1, 0, 1));
        Assert.True(match.TryReserve("a", "smoke_supply", 1, 0, 0, out var opening, channel: "round"));
        Assert.True(match.Complete(opening, () => true, 0));
        for (int i = 0; i < 6; i++)
        {
            Assert.Equal(i < 5, match.TryUse("a", "smoke_supply", 5, 0, i));
            Assert.Equal(i < 3, match.TryUse("a", "blood_he", 3, 0, i));
        }
        match.ObservePlayer(new("a", "reconnected", 2));
        Assert.False(match.TryReserve("a", "smoke_supply", 1, 0, 10, out _, channel: "round"));
        match.EndRound(1);
        match.BeginRound(2, ["a", "b"]);
        Assert.True(match.TryUse("a", "arsenal", 1, 0, 0));
        Assert.True(match.TryUse("a", "blood_he", 3, 0, 0));
    }

    [Fact]
    public void Train_counts_only_traveled_ground_distance_and_stops_after_three_more_smokes()
    {
        var path = new SmokeTrainPath();
        Assert.False(path.Step(500, .016f, true));
        Assert.False(path.Step(170, .25f, false));
        Assert.False(path.Step(179, .25f, true));
        Assert.True(path.Step(11, .016f, true));
        Assert.True(path.Step(170, .25f, true));
        Assert.True(path.Step(180, .25f, true));
        Assert.True(path.Done);
        Assert.False(path.Step(180, .25f, true));
    }

    [Fact]
    public void All_owners_share_a_target_root_cooldown_and_devices_cannot_pull_past_center()
    {
        var targets = new Dictionary<uint, float>();
        Assert.True(RandomOrdnance.TryRoot(targets, 3, 10));
        Assert.False(RandomOrdnance.TryRoot(targets, 3, 11.999f));
        Assert.True(RandomOrdnance.TryRoot(targets, 4, 11));
        Assert.True(RandomOrdnance.TryRoot(targets, 3, 12));
        Assert.Equal(0, RandomOrdnance.DeviceForce(true, 240));
        Assert.Equal(90, RandomOrdnance.DeviceForce(true, 120));
        Assert.Equal(-90, RandomOrdnance.DeviceForce(false, 220));
        Assert.Equal(-30, RandomOrdnance.DeviceForce(false, 30));
        Assert.Equal(0, RandomOrdnance.DeviceForce(false, 221));
    }

    [Fact]
    public void Rifle_speed_does_not_reduce_recoil_and_movement_uses_only_the_stronger_card()
    {
        Assert.Equal(125, RandomOrdnance.FireSpeed("weapon_ak47", 1));
        Assert.Equal(150, RandomOrdnance.FireSpeed("weapon_ak47", 2));
        foreach (var excluded in new[] { "weapon_ssg08", "weapon_awp", "weapon_nova", "weapon_sawedoff" })
            Assert.Equal(100, RandomOrdnance.FireSpeed(excluded, 2));
        Assert.Equal((.3f, .5f), RandomOrdnance.Accuracy(2, 1));
        Assert.Equal((.25f, .25f), RandomOrdnance.Accuracy(2, 2));
        Assert.Equal((0f, 0f), RandomOrdnance.Accuracy(2, 3));
        Assert.Equal((.6f, 1f), RandomOrdnance.Accuracy(1, 0));
        Assert.Equal(new[] { 1f, .5f, .2f, 0f }, Enumerable.Range(0, 4).Select(RandomOrdnance.Recoil));
        Assert.Equal(new[] { .6, .8, .9 }, Enumerable.Range(1, 3).Select(RandomOrdnance.RefundChance));
        Assert.Equal(new[] { .7f, .4f, .1f }, Enumerable.Range(1, 3).Select(RandomOrdnance.FlashScale));
        Assert.Equal(new[] { 1.5f, 1.2f, 1f }, Enumerable.Range(1, 3).Select(RandomOrdnance.CorpseDelay));
        Assert.Equal(new[] { (10, 200, 5), (15, 250, 5), (20, 300, 4) }, Enumerable.Range(1, 3).Select(RandomOrdnance.Station));
    }
}
