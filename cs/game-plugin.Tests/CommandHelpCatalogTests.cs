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
        foreach (var name in new[] { "/acc", "/loadout", "/combat", "/move", "/notice", "/wp_refresh", "/ccmenu_admin", "/ccvote_admin" })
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
    public void Player_catalog_uses_current_commands_and_permissions()
    {
        var player = CommandHelpCatalog.LoadPlayer();
        Assert.Equal(new[] { "/cchp", "/ccmenu", "/ccsource", "/ccvote", "/tac", "/tech", "/unpause" }, player.Entries.Select(entry => entry.Name));
        Assert.All(player.Entries, entry =>
        {
            Assert.StartsWith("css_", entry.Console);
            Assert.NotEmpty(entry.Usage);
            Assert.NotEmpty(entry.WorkedExamples);
        });
        var source = player.Entries.Single(entry => entry.Name == "/ccsource");
        Assert.Equal("css_ccsource", source.Console);
        Assert.Equal(new[] { "/ccsource" }, source.Usage);
        Assert.Contains(source.Notes, note => note.Contains("github.com/GrassBl0ck/caoren-cup"));
        var damage = player.Entries.Single(entry => entry.Name == "/cchp");
        Assert.Equal("css_cchp", damage.Console);
        Assert.Contains(".hp", damage.Usage);
        Assert.Contains(player.DetailPages(damage), page => page.Contains(".hp"));
        Assert.Equal("管理员", player.Entries.Single(entry => entry.Name == "/unpause").Permission);
        Assert.Contains(player.Entries.Single(entry => entry.Name == "/tech").Notes, note => note.Contains("回合冻结时间"));
        Assert.Contains(CommandHelpCatalog.Load().Entries, entry => entry.Name == "/noclip" && entry.Console == "css_noclip");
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
