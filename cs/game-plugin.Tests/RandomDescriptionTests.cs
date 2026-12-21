using CaorenCup.Contracts;
using CaorenCup.Core;
using CaorenCup.Features.InGameMenu;
using CaorenCup.Gamemodes.Random;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class RandomDescriptionTests
{
    [Fact]
    public void All_catalog_levels_have_three_distinct_description_contracts_and_no_meter_units()
    {
        foreach (var card in RandomCatalog.Cards)
        for (var level = 1; level <= card.MaxLevel; level++)
        {
            var view = card.View(level);
            Assert.False(string.IsNullOrWhiteSpace(view.SimpleDescription));
            Assert.False(string.IsNullOrWhiteSpace(view.NumericDescription));
            Assert.False(string.IsNullOrWhiteSpace(view.DetailedDescription));
            Assert.DoesNotContain("米", view.SimpleDescription + view.NumericDescription + view.DetailedDescription);
            Assert.Equal(view.NumericDescription, view.Description(default));
        }
        var upgraded = RandomCatalog.Find("fast_switch")!.View(2);
        Assert.Equal("快手切枪-2级", RandomMenuPresentation.CardTitle(upgraded));
        Assert.Contains("25%", upgraded.Description(RandomDescriptionMode.Detailed));
        Assert.DoesNotContain("15%", upgraded.Description(RandomDescriptionMode.Detailed));
        Assert.DoesNotContain("25%", upgraded.Description(RandomDescriptionMode.Simple));
        Assert.Contains("购买上限：总量12", RandomCatalog.Find("grenade_reserve")!.View(2).NumericDescription);
        var conversion = RandomCatalog.Find("flash_to_he")!.View(1);
        Assert.Contains("可突破购买上限", conversion.NumericDescription);
        Assert.DoesNotContain("每回合", conversion.DetailedDescription);
        Assert.DoesNotContain("50点", RandomCatalog.Find("pocket_medkit")!.View(1).SimpleDescription);
        var tierThree = RandomCatalog.Find("reload_aftercare")!.View(3);
        Assert.DoesNotContain("补满护甲", tierThree.Description(RandomDescriptionMode.Detailed));
        Assert.Contains("补满护甲", tierThree.Description(RandomDescriptionMode.Complete));
    }

    [Fact]
    public void Only_numeric_glyphs_include_percent_signs_but_not_units_or_weapon_identifiers()
    {
        const string text = "持续25秒，恢复25%生命；SSG 08和1v1。移速−12.5单位/秒。";
        var pages = RandomDescriptionRendering.Pages(text, true, 12, 3);
        var runs = pages.SelectMany(page => page.Lines).SelectMany(line => line).ToArray();
        Assert.Equal(text, string.Concat(runs.Select(run => run.Text)));
        Assert.Equal(new[] { "25", "25%", "−12.5" }, runs.Where(run => run.Number).Select(run => run.Text));
        Assert.All(RandomDescriptionRendering.Pages(text, false, 12, 3).SelectMany(page => page.Lines).SelectMany(line => line),
            run => Assert.False(run.Number));
    }

    [Fact]
    public void Detailed_is_the_default_and_mode_survives_saving_other_settings()
    {
        var folder = Path.Combine(Path.GetTempPath(), "caoren-random-test-" + Guid.NewGuid());
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "preferences.json");
        try
        {
            File.WriteAllText(path, """{"x":{"Volume":55}}""");
            var store = new PlayerPreferenceStore(path);
            Assert.Equal(RandomDescriptionMode.Detailed, store.Get("x").RandomDescription);
            store.SetRandomDescription("x", RandomDescriptionMode.Complete);
            store.Set("x", transparency: 30);
            var reopened = new PlayerPreferenceStore(path).Get("x");
            Assert.Equal(RandomDescriptionMode.Complete, reopened.RandomDescription);
            Assert.Equal(55, reopened.Volume);
            Assert.Equal(30, reopened.Transparency);
        }
        finally { Directory.Delete(folder, true); }
    }
}
