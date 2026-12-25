using CaorenCup.WeaponPaints.Core;
using Newtonsoft.Json.Linq;
using Xunit;

namespace CaorenCup.WeaponPaints.Tests;

public sealed class LocalCatalogIntegrationTests
{
    [Fact]
    public void ModelIndexMatchesFirstCatalogRowAndKeepsUnknownFallback()
    {
        var snapshot = LocalCatalogSnapshot.Load(Path.Combine(AppContext.BaseDirectory, "data"));
        var groups = snapshot.LegacySkinMetadata.GroupBy(row =>
            (Weapon: row.Value<int>("weapon_defindex"), Paint: row.Value<int>("paint")));
        foreach (var group in groups)
        {
            Assert.Equal(group.First().Value<bool>("legacy_model"),
                snapshot.IsLegacyModel(group.Key.Weapon, group.Key.Paint));
        }
        Assert.True(snapshot.IsLegacyModel(-1, -1));
        Assert.Equal(0, snapshot.RandomPaint(-1));
        Assert.Contains(snapshot.RandomPaint(7), groups.Where(g => g.Key.Weapon == 7).Select(g => g.Key.Paint));
    }

    [Fact]
    public void PickupRefreshCombinesOnlySameTickAndSameLife()
    {
        var batch = new PickupRefreshBatch();
        var identity = new WeaponRefreshIdentity(42, 123, 456, 2, 1, 3);
        Assert.True(batch.TrySchedule(100, identity));
        Assert.False(batch.TrySchedule(100, identity));
        Assert.True(batch.TrySchedule(100, identity with { SteamId = 43 }));
        Assert.True(batch.TrySchedule(100, identity with { LifeGeneration = 4 }));
        Assert.True(batch.TrySchedule(101, identity));
    }

    [Fact]
    public void BundledCatalog_LoadsEveryRequiredCategoryWithoutImagesOrUrls()
    {
        var snapshot = LocalCatalogSnapshot.Load(Path.Combine(AppContext.BaseDirectory, "data"));

        Assert.True(snapshot[CatalogCategory.Skin].Count > 1000);
        Assert.True(snapshot[CatalogCategory.Glove].Count > 50);
        Assert.True(snapshot[CatalogCategory.Agent].Count > 50);
        Assert.True(snapshot[CatalogCategory.MusicKit].Count > 10);
        Assert.True(snapshot[CatalogCategory.Pin].Count > 100);
        Assert.True(snapshot[CatalogCategory.Sticker].Count > 1000);
        Assert.True(snapshot[CatalogCategory.Keychain].Count > 10);

        foreach (var item in snapshot.AllItems)
        {
            Assert.DoesNotContain("http", item.Key, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("http", item.DisplayName, StringComparison.OrdinalIgnoreCase);
        }
    }
}
