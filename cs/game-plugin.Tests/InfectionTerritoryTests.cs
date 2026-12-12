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

    [Fact]
    public void Unclaimed_territory_starts_gray_and_either_team_can_capture_it()
    {
        var map = LoadDistributedMap();
        var round = new InfectionTerritoryRound(map, TimeSpan.FromSeconds(4));
        const string site = "b-site";
        Assert.Equal(InfectionTerritorySide.CT, round.GetState("ct-home").Owner);
        Assert.Equal(InfectionTerritorySide.T, round.GetState("t-home").Owner);
        Assert.Equal(InfectionTerritorySide.Neutral, round.GetState(site).Owner);
        Assert.Equal(InfectionRedSpawnState.NotRed, round.GetState(site).RedSpawnState);

        void Cover(double now, InfectionTerritoryPresence presence) =>
            round.UpdateCoverage(TimeSpan.FromSeconds(now), new Dictionary<string, InfectionTerritoryPresence> { [site] = presence });

        Cover(0, InfectionTerritoryPresence.Contested);
        Assert.Equal(InfectionTerritorySide.Neutral, round.GetState(site).Owner);
        Cover(2, InfectionTerritoryPresence.CT);
        Assert.Equal(InfectionTerritorySide.CT, round.GetState(site).Owner);
        round.ResetRound();
        Cover(0, InfectionTerritoryPresence.T);
        Assert.Equal(InfectionTerritorySide.T, round.GetState(site).Owner);
        Assert.Equal(InfectionRedSpawnState.Warning, round.GetState(site).RedSpawnState);
    }

    [Theory]
    [InlineData(InfectionTerritoryPresence.T, InfectionTerritoryPresence.CT, InfectionTerritorySide.T, InfectionTerritorySide.CT)]
    [InlineData(InfectionTerritoryPresence.CT, InfectionTerritoryPresence.T, InfectionTerritorySide.CT, InfectionTerritorySide.T)]
    public void Empty_is_instant_but_either_enemy_capture_needs_one_uncontested_second(
        InfectionTerritoryPresence first, InfectionTerritoryPresence attacker,
        InfectionTerritorySide firstOwner, InfectionTerritorySide winner)
    {
        var round = new InfectionTerritoryRound(LoadDistributedMap(), TimeSpan.FromSeconds(4));
        const string site = "b-site";
        void Cover(double at, InfectionTerritoryPresence presence) =>
            round.UpdateCoverage(TimeSpan.FromSeconds(at),
                new Dictionary<string, InfectionTerritoryPresence> { [site] = presence });

        Cover(0, first);
        Assert.Equal(firstOwner, round.GetState(site).Owner);
        Cover(1, attacker);
        Cover(1.9, attacker);
        Assert.Equal(winner, round.GetState(site).CaptureTarget);
        Assert.Equal(TimeSpan.FromMilliseconds(900), round.GetState(site).CaptureProgress);
        Cover(2, InfectionTerritoryPresence.Contested);
        Assert.Equal(firstOwner, round.GetState(site).Owner);
        Assert.Null(round.GetState(site).CaptureTarget);
        Assert.Equal(TimeSpan.Zero, round.GetState(site).CaptureProgress);

        Cover(2.1, attacker);
        Cover(2.4, InfectionTerritoryPresence.None);
        Assert.Null(round.GetState(site).CaptureTarget);
        Cover(3, attacker);
        Cover(3.999, attacker);
        Assert.Equal(firstOwner, round.GetState(site).Owner);
        Cover(4, attacker);
        Assert.Equal(winner, round.GetState(site).Owner);
    }

    [Fact]
    public void Scheduled_spread_does_not_instantly_complete_a_players_pending_capture()
    {
        var map = LoadDistributedMap();
        var round = new InfectionTerritoryRound(map, TimeSpan.FromSeconds(4));
        string target = map.ById["t-home"].Neighbors.First(id => map.ById[id].PermanentSide is null);
        var edge = new InfectionExpansionEdge("t-home", target);
        round.UpdateCoverage(TimeSpan.Zero, new Dictionary<string, InfectionTerritoryPresence>
            { [target] = InfectionTerritoryPresence.CT });
        Assert.Contains(edge, round.GetExpansionOptions());

        round.UpdateCoverage(TimeSpan.FromSeconds(1), new Dictionary<string, InfectionTerritoryPresence>
            { [target] = InfectionTerritoryPresence.T });
        Assert.DoesNotContain(edge, round.GetExpansionOptions());
        Assert.False(round.TryExpandOne(edge));
        Assert.Equal(InfectionTerritorySide.CT, round.GetState(target).Owner);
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
