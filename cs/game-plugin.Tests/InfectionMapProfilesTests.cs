using System.Numerics;
using CaorenCup.Gamemodes.Infection;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class InfectionMapProfilesTests
{
    [Fact]
    public void Every_additional_map_carries_its_own_territory_and_bomb_sites()
    {
        Assert.Equal(10, InfectionStockMaps.All.Count);
        var fingerprints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in InfectionStockMaps.All.Where(m => m != "de_dust2"))
        {
            var directory = AppContext.BaseDirectory;
            using var file = File.OpenRead(InfectionStockMaps.ReadTerritoryPath(directory, id));
            var profile = InfectionTerritoryMap.LoadOfflineCandidate(file);
            var bombs = InfectionBombSites.Load(directory, id);
            Assert.Equal(id, profile.Revision.Map);
            Assert.True(fingerprints.Add(profile.Revision.NavigationSha256));
            Assert.NotEqual(bombs.A.Model, bombs.B.Model);
            Assert.InRange(bombs.A.Hints.Count, 1, 8);
            Assert.InRange(bombs.B.Hints.Count, 1, 8);
            Assert.NotEmpty(profile.OfflineNativeTSpawns);
            Assert.NotEmpty(profile.Portals);
            Assert.True(InfectionMapGate.Allows(profile, id, profile.Revision.NavigationSha256, _ => true));
            Assert.False(InfectionMapGate.Allows(profile, "de_dust2", profile.Revision.NavigationSha256, _ => true));
        }
    }

    [Fact]
    public void Configured_bomb_sites_require_correct_models_and_in_bounds_floor()
    {
        var a = new InfectionEventBrush(InfectionEventSiteLabel.A, "a", Vector3.Zero, new(10), 10, 20);
        var b = new InfectionEventBrush(InfectionEventSiteLabel.B, "b", new(20), new(30), 11, 21);
        var profileSites = new InfectionBombSites("test hash",
            new("a", a.Min, a.Max, [new(5)]), new("b", b.Min, b.Max, [new(25)]));

        Assert.Equal((20, 21), SiteIndices(InfectionEventSites.ResolveProfile([b, a], profileSites, hint => hint)));
        Assert.Throws<InvalidOperationException>(() => InfectionEventSites.ResolveProfile(
            [a, b with { Model = "another" }], profileSites, hint => hint));
        Assert.Throws<InvalidOperationException>(() => InfectionEventSites.ResolveProfile(
            [a, b with { Max = new(40) }], profileSites, hint => hint));
        Assert.Throws<InvalidOperationException>(() => InfectionEventSites.ResolveProfile(
            [a, b], profileSites, hint => hint + 10 * Vector3.UnitZ));

        static (int, int) SiteIndices((InfectionEventSite A, InfectionEventSite B) sites)
            => (sites.A.Index, sites.B.Index);
    }
}
