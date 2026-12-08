using CaorenCup.Gamemodes.Infection;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class InfectionTerritoryTests
{
    [Fact]
    public void Distributed_dust2_config_requires_matching_map_nav_revision_and_live_geometry()
    {
        var map = LoadDistributedMap();
        Assert.Equal(14, map.Territories.Count);
        Assert.Equal(18, map.Portals.Count);
        Assert.Equal(2131, map.TerritoryIdByArea.Count);
        Assert.Equal(15, map.OfflineNativeTSpawns.Count);

        bool UnexpectedProbe(InfectionTerritoryMap _) => throw new InvalidOperationException("Rejected map reached the live geometry probe.");
        Assert.False(InfectionMapGate.Allows(map, "de_mirage", map.Revision.NavigationSha256, UnexpectedProbe));
        Assert.False(InfectionMapGate.Allows(map, "de_dust2", new string('0', 64), UnexpectedProbe));
        Assert.False(InfectionMapGate.Allows(map, "de_dust2", map.Revision.NavigationSha256, _ => false));
        Assert.True(InfectionMapGate.Allows(map, "de_dust2", map.Revision.NavigationSha256.ToUpperInvariant(), _ => true));
    }

    [Fact]
    public void B_site_cannot_spawn_infected_during_warning_or_after_guard_reclaim()
    {
        var session = new InfectionTerritorySession(LoadDistributedMap(), new(60, 144, 4), 0, new Random(12));
        var warnings = new List<int>();
        void Cover(double at, InfectionTerritoryPresence presence) => session.Observe(at,
            () => new Dictionary<string, InfectionTerritoryPresence> { ["b-site"] = presence },
            _ => false, (_, _, _) => { }, warnings.Add, force: true);

        var site = session.SelectSpawn(_ => InfectionSpawnClearance.Clear);
        Assert.Equal(InfectionSpawnTier.NativeT, site.Tier);
        Cover(1, InfectionTerritoryPresence.T);
        Assert.Equal(1, Assert.Single(warnings));
        Cover(4.999, InfectionTerritoryPresence.T);
        Assert.Equal(InfectionSpawnTier.NativeT, session.SelectSpawn(_ => InfectionSpawnClearance.Clear).Tier);
        Cover(5, InfectionTerritoryPresence.Contested);
        Assert.Equal("b-site", session.SelectSpawn(_ => InfectionSpawnClearance.Clear).Candidate?.TerritoryId);

        Cover(6, InfectionTerritoryPresence.CT);
        Cover(6.999, InfectionTerritoryPresence.CT);
        Assert.Equal(InfectionSpawnTier.Frontline, session.SelectSpawn(_ => InfectionSpawnClearance.Clear).Tier);
        Cover(7, InfectionTerritoryPresence.CT);
        Assert.Equal(InfectionSpawnTier.NativeT, session.SelectSpawn(_ => InfectionSpawnClearance.Clear).Tier);
    }

    [Theory]
    [InlineData(0.6f, 0.6f)]
    [InlineData(1.3f, 0.8f)]
    public void Leaving_infection_buffer_restores_the_latest_outside_speed(float outsideSpeed, float inBuffer)
    {
        var caps = new InfectionSpeedCaps();
        float current = 1.1f;
        caps.Apply(1, current, 0.8f, value => current = value);
        Assert.Equal(0.8f, current);

        current = outsideSpeed;
        caps.Apply(1, current, 0.8f, value => current = value);
        Assert.Equal(inBuffer, current);

        caps.Release(1, current, value => current = value);
        Assert.Equal(outsideSpeed, current);
        Assert.Empty(caps.Owned);
    }

    private static InfectionTerritoryMap LoadDistributedMap()
    {
        using var input = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "maps", "de_dust2.territory.json"));
        return InfectionTerritoryMap.LoadOfflineCandidate(input);
    }
}
