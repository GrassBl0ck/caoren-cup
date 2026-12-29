using System.Numerics;
using CaorenCup.Gamemodes.Infection;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class InfectionMapProfilesTests
{
    [Fact]
    public void Ramp_support_must_be_the_same_walkable_plane_not_a_ledge_or_another_floor()
    {
        var ramp = Vector3.Normalize(new Vector3(.25f, 0, 1));
        Assert.True(InfectionSpawnTrace.SameRamp(ramp, ramp, 4));
        var diagonal = Vector3.Normalize(new Vector3(-.25f, .125f, 1));
        Assert.True(InfectionSpawnTrace.SameRamp(diagonal, diagonal, 6));
        Assert.False(InfectionSpawnTrace.SameRamp(ramp, Vector3.UnitZ, 4));
        Assert.False(InfectionSpawnTrace.SameRamp(ramp, ramp, 8));
        Assert.False(InfectionSpawnTrace.SameRamp(Vector3.UnitZ, Vector3.UnitZ, 1));
        Assert.False(InfectionSpawnTrace.SameRamp(ramp, ramp, float.NaN));
        Assert.False(InfectionSpawnTrace.SameRamp(ramp, new(float.NaN, 0, ramp.Z), 4));
        var steep = Vector3.Normalize(new Vector3(1, 0, .5f));
        Assert.False(InfectionSpawnTrace.SameRamp(steep, steep, 32));
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(1u)]
    public void Round_start_can_append_native_areas_but_cannot_replace_or_reorder_the_verified_mesh(uint first)
    {
        using var file = File.OpenRead(InfectionStockMaps.ReadTerritoryPath(AppContext.BaseDirectory, "de_cbble"));
        var map = InfectionTerritoryMap.LoadOfflineCandidate(file);
        var native = new Dictionary<uint, string> { [first] = "A", [first + 1] = "B" };
        IReadOnlyDictionary<uint, string>? Bind() => InfectionNavigationCompatibility.Bind(
            map, "de_cbble", map.Revision.NavigationSha256, 2, () => native,
            bound => bound.Count == 2 && bound[1] == "A" && bound[2] == "B");

        Assert.NotNull(Bind());
        native.Add(first + 2, "round-only");
        var areas = Bind();
        Assert.NotNull(areas);
        Assert.False(areas.ContainsKey(3));
        native[first + 1] = "not B";
        Assert.Null(Bind());
        native.Remove(first + 1);
        Assert.Null(Bind());
        native[first + 1] = "B";
        native.Add(first + 4, "after gap");
        Assert.Null(Bind());
        native.Clear();
        Assert.Null(Bind());
    }

    [Fact]
    public void Every_gate_has_two_distinct_walkable_sides()
    {
        foreach (var id in InfectionStockMaps.All)
        {
            using var file = File.OpenRead(InfectionStockMaps.ReadTerritoryPath(AppContext.BaseDirectory, id));
            var map = InfectionTerritoryMap.LoadOfflineCandidate(file);
            foreach (var portal in map.Portals)
            {
                var a = portal.FirstPosition;
                var b = portal.SecondPosition;
                var length = Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
                Assert.True(length is >= 1 and <= 256 && portal.HeightDelta <= 36,
                    $"{id}: {portal.FirstTerritoryId} -> {portal.SecondTerritoryId} cannot cross.");
            }
        }
    }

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
