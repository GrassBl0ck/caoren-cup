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

    public static IEnumerable<object[]> StockMaps() => InfectionStockMaps.All.Select(name => new object[] { name });

    [Theory]
    [MemberData(nameof(StockMaps))]
    public void Every_stock_territory_rejects_early_or_blocked_spawns_and_resets(string name)
    {
        using var file = File.OpenRead(InfectionStockMaps.ReadTerritoryPath(AppContext.BaseDirectory, name));
        var map = InfectionTerritoryMap.LoadOfflineCandidate(file);
        var round = new InfectionTerritoryRound(map, TimeSpan.FromSeconds(4));
        var random = new Random(19);
        foreach (var zone in map.Territories)
        {
            var front = new HashSet<string> { zone.Id };
            void Observe(double seconds, InfectionTerritoryPresence presence) =>
                round.UpdateCoverage(TimeSpan.FromSeconds(seconds),
                    new Dictionary<string, InfectionTerritoryPresence> { [zone.Id] = presence });
            InfectionSpawnSelection TrySpawn(InfectionSpawnClearance result) =>
                round.SelectSpawn(front, point => point.TerritoryId == zone.Id ? result : InfectionSpawnClearance.Blocked, random);

            round.ResetRound();
            Assert.Equal(zone.InitialSide, round.GetState(zone.Id).Owner);
            if (zone.PermanentSide is { } fixedSide)
            {
                Observe(0, InfectionTerritoryPresence.CT);
                Observe(2, InfectionTerritoryPresence.T);
                Assert.Equal(fixedSide, round.GetState(zone.Id).Owner);
                Assert.NotEqual(InfectionSpawnTier.Frontline, TrySpawn(InfectionSpawnClearance.Clear).Tier);
                continue;
            }

            Observe(0, InfectionTerritoryPresence.T);
            Observe(3.999, InfectionTerritoryPresence.None);
            Assert.Equal(InfectionSpawnTier.NativeT, TrySpawn(InfectionSpawnClearance.Clear).Tier);
            Observe(4, InfectionTerritoryPresence.None);
            Assert.Equal(InfectionSpawnTier.NativeT, TrySpawn(InfectionSpawnClearance.Occupied).Tier);
            var spawn = TrySpawn(InfectionSpawnClearance.Clear);
            if (zone.SpawnCandidates.Count == 0) Assert.Equal(InfectionSpawnTier.NativeT, spawn.Tier);
            else
            {
                Assert.Equal(InfectionSpawnTier.Frontline, spawn.Tier);
                Assert.Contains(spawn.Candidate, zone.SpawnCandidates);
            }
            Observe(5, InfectionTerritoryPresence.CT);
            Observe(6, InfectionTerritoryPresence.Contested);
            Assert.Equal(InfectionTerritorySide.T, round.GetState(zone.Id).Owner);
            Observe(7, InfectionTerritoryPresence.CT);
            Observe(8, InfectionTerritoryPresence.CT);
            Assert.Equal(InfectionTerritorySide.CT, round.GetState(zone.Id).Owner);
            Assert.Equal(InfectionSpawnTier.NativeT, TrySpawn(InfectionSpawnClearance.Clear).Tier);
            round.ResetRound();
            Assert.Equal(InfectionTerritorySide.Neutral, round.GetState(zone.Id).Owner);
        }
    }

    [Fact]
    public void Closing_in_the_warning_cancels_pending_curtain_updates()
    {
        var session = new InfectionTerritorySession(LoadDistributedMap(), new(60, 144, 4), 0, new Random(1));
        session.Observe(0, () => new Dictionary<string, InfectionTerritoryPresence> { ["b-site"] = InfectionTerritoryPresence.T },
            _ => false, (_, _, _) => Assert.Fail("Cannot publish a wall after close"), _ => session.Close(() => { }));
        Assert.Null(session.StateAt("b-site"));
    }

    [Fact]
    public void Closing_while_painting_stops_remaining_curtains_and_repeated_close_still_retries_cleanup()
    {
        var session = new InfectionTerritorySession(LoadDistributedMap(), new(60, 144, 4), 0, new Random(1));
        int paints = 0, clears = 0;
        void Clear() => clears++;
        session.Observe(0, () => new Dictionary<string, InfectionTerritoryPresence>(), _ => false,
            (_, _, _) =>
            {
                paints++;
                session.Close(Clear);
            }, _ => { });
        Assert.Equal(1, paints);
        session.Close(Clear);
        Assert.Equal(2, clears);
    }

    [Fact]
    public void Closing_during_clearance_rejects_the_old_spawn_and_stops_further_probes()
    {
        var session = new InfectionTerritorySession(LoadDistributedMap(), new(60, 144, 0), 0, new Random(1));
        session.Observe(0, () => new Dictionary<string, InfectionTerritoryPresence> { ["b-site"] = InfectionTerritoryPresence.T },
            _ => false, (_, _, _) => { }, _ => { });
        int probes = 0;
        var result = session.SelectSpawn(_ =>
        {
            probes++;
            session.Close(() => { });
            return InfectionSpawnClearance.Clear;
        });
        Assert.Equal(InfectionSpawnTier.NativeT, result.Tier);
        Assert.Null(result.Candidate);
        Assert.Equal(1, probes);
        Assert.Null(session.StateAt("b-site"));
    }

    private static InfectionTerritoryMap LoadDistributedMap()
    {
        using var input = File.OpenRead(Path.Combine(AppContext.BaseDirectory, "maps", "de_dust2.territory.json"));
        return InfectionTerritoryMap.LoadOfflineCandidate(input);
    }
}
