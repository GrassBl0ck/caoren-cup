using CaorenCup.Contracts;
using CaorenCup.Features.InGameMenu;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class CommandHelpCatalogTests
{
    [Fact]
    public void Embedded_catalog_is_complete_unique_and_alphabetically_ordered()
    {
        var catalog = CommandHelpCatalog.Load();
        Assert.Equal(42, catalog.Entries.Count);
        Assert.Equal(catalog.Entries.OrderBy(e => e.Name.TrimStart('/'), StringComparer.OrdinalIgnoreCase), catalog.Entries);
        Assert.Equal(catalog.Entries.Count, catalog.Entries.Select(e => e.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(catalog.Entries, e => { Assert.NotEmpty(e.Usage); Assert.NotEmpty(e.Parameters); Assert.NotEmpty(e.Sources); });
        foreach (var name in new[] { "/acc", "/loadout", "/combat", "/move", "/notice", "/wp_refresh", "/crcvote_admin" })
            Assert.Contains(catalog.Entries, e => e.Name == name);
    }

    [Fact]
    public void Admin_help_contains_no_retired_duel_command_references()
    {
        var entries = System.Text.Json.JsonSerializer.Serialize(CommandHelpCatalog.Load().Entries);
        Assert.DoesNotMatch(@"(?i)(?:/|\bcss_)(?:duel(?:_maps?)?|dp|dr)\b", entries);
    }

    [Fact]
    public void Private_help_and_admin_menu_use_the_same_precise_parameter_text()
    {
        var catalog = CommandHelpCatalog.Load();
        foreach (string name in new[] { "/kh", "/dj", "/hpcap", "/hd", "/fv", "/fh", "/dmg", "/ammo" })
        {
            var entry = catalog.Entries.Single(e => e.Name == name);
            var lines = CaorenCupCommandHelp.Lines(name).ToArray();
            Assert.Contains(entry.Console, lines[0]);
            Assert.All(entry.Usage, usage => Assert.Contains($"用法：{usage}", lines));
            Assert.All(entry.Parameters, parameter => Assert.Contains($"参数：{parameter}", lines));
        }
        Assert.Contains(CaorenCupCommandHelp.Lines("/hpcap"), line => line.Contains("/hpcap 0 99"));
        Assert.Contains(CaorenCupCommandHelp.Lines("/fv"), line => line.Contains("/friends_vine"));
        Assert.Contains(CaorenCupCommandHelp.Lines("/kh"), line => line.Contains("/kh ct -10"));
    }

    [Fact]
    public void Player_catalog_contains_only_normal_match_commands()
    {
        var player = CommandHelpCatalog.LoadPlayer();
        Assert.Equal(new[] { ".ready", ".tac", ".tech", ".unpause", ".unready" }, player.Entries.Select(entry => entry.Name));
        Assert.Equal(1, player.ListPageCount);
        Assert.Equal(player.Entries.OrderBy(e => e.Name.TrimStart('/'), StringComparer.OrdinalIgnoreCase), player.Entries);
        Assert.All(player.Entries, entry =>
        {
            Assert.Equal("MatchZy · 对局", entry.Module);
            Assert.StartsWith("css_", entry.Console);
            Assert.NotEmpty(entry.Usage);
            Assert.NotEmpty(entry.WorkedExamples);
            Assert.All(entry.Sources, source => Assert.Contains("/MatchZy/blob/0.8.15/", source));
        });
        Assert.Contains("/tech", player.Entries.Single(entry => entry.Name == ".tech").Usage);
        Assert.DoesNotContain(".pause", player.Entries.Single(entry => entry.Name == ".tech").Usage);
        Assert.Contains(CommandHelpCatalog.Load().Entries, entry => entry.Name == "/noclip" && entry.Console == "css_noclip");
        Assert.Contains(player.Entries.Single(entry => entry.Name == ".unpause").Notes, note => note.Contains("双方"));
        Assert.DoesNotContain(CommandHelpCatalog.Load().Entries, e => e.Name == "/status");
    }

    [Fact]
    public void Paging_covers_each_entry_once_and_clamps_invalid_page_indices()
    {
        var catalog = CommandHelpCatalog.Load();
        var pages = Enumerable.Range(0, catalog.ListPageCount).SelectMany(catalog.ListPage).ToArray();
        Assert.Equal(catalog.Entries, pages);
        Assert.Equal(catalog.ListPage(0), catalog.ListPage(-100));
        Assert.Equal(catalog.ListPage(catalog.ListPageCount - 1), catalog.ListPage(1000));
    }

    [Fact]
    public void Important_parameter_meanings_match_verified_code_and_native_cvars()
    {
        var catalog = CommandHelpCatalog.Load();
        var loadout = catalog.Entries.Single(e => e.Name == "/loadout");
        Assert.Contains(loadout.Parameters, text => text.Contains("2仅T、3仅CT"));
        var ammo = catalog.Entries.Single(e => e.Name == "/ammo");
        Assert.Contains(ammo.Parameters, text => text.Contains("不支持 -"));
        Assert.True(catalog.DetailLines(loadout).Count > CommandHelpCatalog.DetailPageSize);
    }
}
