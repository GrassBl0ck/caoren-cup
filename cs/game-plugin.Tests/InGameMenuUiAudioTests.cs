using System.Text.Json;
using System.Xml.Linq;
using CaotaiCup.Contracts;
using CaotaiCup.Core;
using CaotaiCup.Features.InGameMenu;
using CaotaiCup.QOL.PlaySound;
using Xunit;

namespace CaotaiCup.GamePlugin.Tests;

public sealed class InGameMenuUiAudioTests
{
    private static string TestPath(string name) => Path.Combine(AppContext.BaseDirectory, "ui-audio-tests", Guid.NewGuid().ToString("N"), name);
    [Theory]
    [InlineData(false, false, false)] // 普通玩家，无论聊天还是客户端控制台均不能重置。
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    public void Reset_permission_guards_the_side_effect(bool server, bool root, bool expected)
    {
        var calls = 0;
        Assert.Equal(expected, ResetCommandPolicy.Run(server, root, () => calls++));
        Assert.Equal(expected ? 1 : 0, calls);
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Failed_preference_write_is_not_committed_by_another_player(bool core)
    {
        var path = TestPath("preference.json");
        var shared = new PlayerPreferenceStore(path);
        var menu = new MenuPreferences(path);
        void Set(string id, int value)
        {
            if (core) shared.Set(id, volume: value);
            else menu.Set(id, volume: value);
        }
        Set("a", 42);
        Directory.CreateDirectory(path + ".tmp");
        var failure = Record.Exception(() => Set("a", 10));
        Assert.True(failure is IOException or UnauthorizedAccessException);
        Directory.Delete(path + ".tmp");
        Set("b", 23);
        var restart = new PlayerPreferenceStore(path);
        Assert.Equal(42, restart.Get("a").Volume);
        Assert.Equal(23, restart.Get("b").Volume);
    }

    [Fact]
    public void One_percent_values_survive_legacy_and_core_reload()
    {
        var legacyPath = TestPath("legacy.json");
        var legacy = new MenuPreferences(legacyPath);
        legacy.Set("a", 51, 52);
        legacy.Set("b", 99, 1);
        Assert.Equal(new MenuPreference(51, 52), new MenuPreferences(legacyPath).Get("a"));
        var corePath = TestPath("core.json"); var core = new PlayerPreferenceStore(corePath);
        new MenuPreferences(legacyPath).EnsureImported(core);
        core.Set("a", volume: 53);
        Assert.Equal(new CaotaiCupPreference(51, 53), new PlayerPreferenceStore(corePath).Get("a"));
        Assert.Equal(new CaotaiCupPreference(99, 1), new PlayerPreferenceStore(corePath).Get("b"));
        Assert.True(File.Exists(legacyPath));
        Assert.NotEmpty(Directory.GetFiles(Path.GetDirectoryName(legacyPath)!, "legacy.json.bak-migration-*"));
    }
    [Fact]
    public void Completed_migration_does_not_reimport_old_values_after_core_changes_and_restart()
    {
        var path = TestPath("core.json");
        var legacy = new Dictionary<string, CaotaiCupPreference> { ["a"] = new(5, 95) };
        var first = new PlayerPreferenceStore(path);
        first.ImportLegacy(legacy);
        first.Set("a", 51, 52);
        var restarted = new PlayerPreferenceStore(path);
        restarted.ImportLegacy(legacy);
        Assert.Equal(new CaotaiCupPreference(51, 52), restarted.Get("a"));
        restarted.Set("a", volume: 53);
        Assert.Equal(53, new PlayerPreferenceStore(path).Get("a").Volume);
    }
    [Fact]
    public void Changed_legacy_data_after_completed_import_requires_review()
    {
        var path = TestPath("core.json");
        var core = new PlayerPreferenceStore(path);
        core.ImportLegacy(new Dictionary<string, CaotaiCupPreference> { ["a"] = new(5, 95) });
        core.Set("a", 51, 52);
        Assert.Throws<InvalidDataException>(() => new PlayerPreferenceStore(path)
            .ImportLegacy(new Dictionary<string, CaotaiCupPreference> { ["a"] = new(10, 95) }));
        Assert.Equal(new CaotaiCupPreference(51, 52), new PlayerPreferenceStore(path).Get("a"));
    }
    [Fact]
    public void A_single_conflict_prevents_all_imports_and_preserves_existing_file()
    {
        var path = TestPath("core.json"); var core = new PlayerPreferenceStore(path);
        core.Set("a", 51, 52); var before = File.ReadAllText(path);
        Assert.Throws<InvalidDataException>(() => core.ImportLegacy(new Dictionary<string, CaotaiCupPreference>
            { ["a"] = new(50, 52), ["b"] = new(25, 25) }));
        Assert.Equal(before, File.ReadAllText(path));
        Assert.Equal(new CaotaiCupPreference(), core.Get("b"));
    }
    [Fact]
    public void Damaged_preferences_cannot_be_overwritten_by_defaults()
    {
        var path = TestPath("broken.json"); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{broken"); var core = new PlayerPreferenceStore(path);
        Assert.NotNull(core.ReadError);
        Assert.Throws<IOException>(() => core.Set("a", 51, 52));
        Assert.Equal(new CaotaiCupPreference(51, 52), core.Get("a"));
        Assert.Equal("{broken", File.ReadAllText(path));
    }
    [Theory]
    [InlineData(0, 1f, 0f)]
    [InlineData(52, 0.5f, 0.26f)]
    [InlineData(100, 1f, 1f)]
    public void Sound_volume_is_per_player_and_zero_is_silent(int personal, float source, float expected) =>
        Assert.Equal(expected, CaorenAudioPolicy.Volume(personal, source), 4);
    [Theory]
    [InlineData("sounds/custom/a.vsnd_c", true)]
    [InlineData("Player.Damage", true)]
    [InlineData("a\";volume 1", false)]
    [InlineData("../a.vsnd_c", false)]
    [InlineData("-a.vsnd_c", false)]
    public void Audio_paths_cannot_inject_client_commands(string value, bool expected) =>
        Assert.Equal(expected, CaorenAudioPolicy.IsSafeSource(value));
    [Fact]
    public void Unverified_controls_return_failure_without_changing_game_sound()
    {
        var audio = new CaorenAudioService();
        Assert.False(audio.Capabilities.TargetedStop);
        Assert.False(audio.Capabilities.PauseResume);
        Assert.False(audio.Capabilities.Seek);
        Assert.All(Enum.GetValues<CaorenAudioControl>(), op => Assert.False(audio.Control(CaorenAudioChannel.Music, op).Success));
        Assert.False(audio.Play("missing").Success);
    }
    [Fact]
    public void Every_help_example_has_an_effect_and_parameter_colors_do_not_repeat()
    {
        Assert.Equal(CommandHelpCatalog.ParameterColors.Count, CommandHelpCatalog.ParameterColors.Distinct().Count());
        foreach (var catalog in new[] { CommandHelpCatalog.Load(), CommandHelpCatalog.LoadPlayer() })
        foreach (var entry in catalog.Entries)
        {
            Assert.Equal(entry.Examples.Length, entry.WorkedExamples.Length);
            foreach (var example in entry.WorkedExamples)
            {
                Assert.NotEmpty(example.Effect);
                var commandParameters = example.Command.Where(f => f.Parameter != null).Select(f => f.Parameter).ToHashSet();
                Assert.Equal(commandParameters, example.Effect.Where(f => f.Parameter != null).Select(f => f.Parameter).ToHashSet());
            }
            foreach (var page in catalog.DetailFragmentPages(entry))
            {
                Assert.True(page.Count <= CommandHelpCatalog.DetailPageSize);
                Assert.False(page.LastOrDefault()?.Heading == true, "标题不能独自停留在页尾：" + entry.Name);
                Assert.All(page, row => Assert.True(row.Fragments.Count <= CommandHelpCatalog.DetailFragmentsPerRow));
            }
        }
        var dj = CommandHelpCatalog.Load().Entries.Single(e => e.Name == "/dj");
        Assert.Contains(dj.Parameters, p => p.Contains("1 次额外空中跳跃"));
        Assert.Contains(CommandHelpCatalog.Load().DetailFragmentPages(dj).SelectMany(page => page).SelectMany(row => row.Fragments), fragment => fragment.Parameter != null);
        Assert.DoesNotContain(CommandHelpCatalog.Load().DetailPages(dj), page => page.Contains("<font") || page.Contains("<b>"));
    }
    [Fact]
    public void Production_layouts_have_unique_ids_safe_hints_and_separate_back_and_exit_buttons()
    {
        var repository = FindRepository();
        var resourceRoot = Path.Combine(repository, "game-plugin", "Features", "InGameMenu", "resources", "panorama");
        foreach (var name in new[] { "caoren_admin_menu", "caoren_player_menu", "caoren_vote" })
        {
            var doc = XDocument.Load(Path.Combine(resourceRoot, "layout", "custom_game", name + ".vxml"));
            Assert.DoesNotContain(doc.Descendants().Attributes(), attribute => attribute.Name.LocalName == "html");
            var ids = doc.Descendants().Attributes("id").Select(a => a.Value).ToArray();
            Assert.Equal(ids.Length, ids.Distinct().Count());
            Assert.DoesNotContain(ids, id => id is "settings_preview" or "player_guide_open" or "player_open_guide");
            var prefix = name == "caoren_admin_menu" ? "admin" : name == "caoren_player_menu" ? "player" : "vote";
            Assert.Contains(prefix + "_exit", ids);
            Assert.Contains(prefix + "_back", ids);
            Assert.DoesNotContain(doc.Descendants().Attributes("class"), attribute => attribute.Value.Contains("mainmenu-content__container"));
            foreach (var button in doc.Descendants("Button").Where(button => button.Attribute("id") != null))
            {
                Assert.DoesNotContain(button.Descendants("Panel"), panel => ((string?)panel.Attribute("class"))?.StartsWith("CaorenHoverHint") == true);
                var buttonClasses = ((string?)button.Attribute("class") ?? "").Split(' ');
                Assert.DoesNotContain("PopupButton", buttonClasses);
                Assert.DoesNotContain("content-navbar__tabs__btn", buttonClasses);
                // A position picker is one spatial control. Its cells highlight the target under the cursor;
                // opening a tooltip over every cell would cover its neighbouring targets.
                if (name == "caoren_player_menu" && buttonClasses.Contains("EditCell"))
                {
                    Assert.Matches(@"^cell_(?:[0-9]|1[0-6])_(?:[0-9]|10)$", (string)button.Attribute("id")!);
                    Assert.Equal("CellRow", (string?)button.Parent?.Attribute("class"));
                    Assert.Contains(button.Ancestors(), panel => (string?)panel.Attribute("id") == "hud_editor");
                    continue;
                }
                var buttonId = (string)button.Attribute("id")!;
                var host = button.Parent!;
                if (buttonClasses.Contains("PlayerHomeAction"))
                {
                    Assert.Equal("player_home", (string?)host.Attribute("id"));
                    Assert.NotEmpty((string?)button.Element("Label")?.Attribute("text") ?? "");
                    continue;
                }
                if (buttonClasses.Contains("AdminTaskButton"))
                {
                    Assert.NotNull(button.Element("Label")?.Attribute("text"));
                    Assert.Equal("caoren_admin_menu", name);
                    continue;
                }
                if (name == "caoren_player_menu" && buttonClasses.Contains("RbPageStep"))
                {
                    Assert.Matches(@"^random_offer_(?:prev|next)_[0-2]$", buttonId);
                    Assert.Equal("random_offer_actions_" + buttonId[^1], (string?)host.Attribute("id"));
                    Assert.Equal("random_lock_bar", (string?)host.Parent?.Attribute("id"));
                    Assert.Contains((string)button.Element("Label")!.Attribute("text")!, new[] { "‹", "›" });
                    continue;
                }
                if (name == "caoren_player_menu" && buttonClasses.Contains("RbBaseTile"))
                {
                    Assert.Matches("^random_base_(Speed|Health|Damage)$", buttonId);
                    Assert.Equal("random_base_upgrades", (string?)host.Attribute("id"));
                    Assert.Contains(button.Descendants("Label"), label =>
                        (string?)label.Attribute("text") == "{s:random_base_cost_" + buttonId["random_base_".Length..] + "}");
                    continue;
                }
                if (name == "caoren_player_menu" && buttonClasses.Contains("RbOwnedCard"))
                {
                    Assert.Matches("^random_owned_item_[0-9]+$", buttonId);
                    Assert.Equal("RbOwnedRow", (string?)host.Attribute("class"));
                    Assert.Contains(button.Elements("Label"), label => ((string?)label.Attribute("class") ?? "").Split(' ').Contains("RbOwnedDescription"));
                    Assert.Contains(button.Elements("Panel"), panel => ((string?)panel.Attribute("class") ?? "").Split(' ').Contains("RbStyledDescription"));
                    continue;
                }
                Assert.Equal(buttonId + "_host", (string?)host.Attribute("id"));
                if (buttonId == "player_home_open" ||
                    host.Ancestors().Any(panel => (string?)panel.Attribute("id") is "admin_categories" or "equipment_operations" or "random_footer")
                    || buttonId.StartsWith("trail_up_", StringComparison.Ordinal))
                {
                    Assert.DoesNotContain(host.Elements("Panel"), panel => ((string?)panel.Attribute("class"))?.StartsWith("CaorenHoverHint") == true);
                    continue;
                }
                var hint = Assert.Single(host.Elements("Panel"), panel => ((string?)panel.Attribute("class"))?.StartsWith("CaorenHoverHint") == true);
                Assert.Equal("false", (string?)hint.Attribute("hittest"));
                var label = Assert.Single(hint.Elements("Label"));
                Assert.Equal("false", (string?)label.Attribute("hittest"));
                Assert.NotEmpty((string?)label.Attribute("text") ?? "");
            }
            if (name == "caoren_vote")
            {
                for (var i = 0; i < 4; i++)
                {
                    var row = Assert.Single(doc.Descendants("Button"), button => (string?)button.Attribute("id") == "vote_option_" + i);
                    Assert.Equal("{s:vote_option" + i + "}", (string?)row.Element("Label")?.Attribute("text"));
                }
                Assert.Contains(doc.Descendants("Label"), label => (string?)label.Attribute("text") == "{s:notice_options}");
                Assert.DoesNotContain(doc.Descendants("Label"), label => ((string?)label.Attribute("text"))?.StartsWith("{s:vote_action") == true);
            }
            Assert.DoesNotContain(doc.Descendants("Label"), label => (string?)label.Attribute("text") is { } text && text.StartsWith("背景模糊："));
            if (name != "caoren_vote")
            {
                foreach (var kind in new[] { "alpha", "volume" })
                foreach (var delta in new[] { "minus5", "minus1", "plus1", "plus5" }) Assert.Contains($"settings_{kind}_{delta}", ids);
            }
        }
        var style = File.ReadAllText(Path.Combine(resourceRoot, "styles", "custom_game", "caoren_admin_menu.vcss"));
        Assert.Contains(".CaorenSettings.UserAlpha51", style);
        Assert.Contains(".CaorenSettings.UserAlpha99", style);
        Assert.Contains(".CaorenSettings.UserAlpha1 { background-color: #141414fc; }", style);
        Assert.Contains(".CaorenSettings.UserAlpha0 { background-color: #141414ff; }", style);
        Assert.Contains(".CaorenSettings.UserAlpha100 { background-color: #14141400; }", style);
        Assert.Contains("position: 0px 0px 0px", style);
        Assert.DoesNotContain("Button:hover > .CaorenHoverHint", style);
        Assert.Contains("font-weight: bold; color: #ff6262ff", style);
        Assert.Contains(".CaorenNumberSteps { width: 320px; max-width: 100%;", style);
        Assert.Contains(".CaorenPreferencesRow { width: 100%; height: fit-children; flow-children: down;", style);
        Assert.Contains(".CaorenNumberSteps .CaorenNumberHost { width: 54px;", style);
        Assert.Contains(".CaorenNumberSteps .CaorenPreferenceValue { width: 88px;", style);
        Assert.Contains(".CaorenSettingsContent { width: 946px; padding: 0px;", style);
        Assert.DoesNotContain(".CaorenNumberSlot", style);
        Assert.DoesNotContain(" > ", style);
    }

    [Fact]
    public void Shipped_layouts_only_use_elements_and_attributes_accepted_by_CustomHud()
    {
        var layouts = Path.Combine(FindRepository(), "game-plugin", "Features", "InGameMenu",
            "resources", "panorama", "layout", "custom_game");
        var allowed = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["root"] = [],
            ["styles"] = [],
            ["include"] = ["src"],
            ["Panel"] = ["id", "class", "hittest"],
            ["Label"] = ["id", "class", "hittest", "text"],
            ["Image"] = ["id", "class", "hittest", "src"],
            ["Button"] = ["id", "class"],
        };
        var files = Directory.GetFiles(layouts, "*.vxml");
        Assert.NotEmpty(files);
        var invalid = new List<string>();
        foreach (var file in files)
        foreach (var element in XDocument.Load(file).Descendants())
        {
            if (!allowed.TryGetValue(element.Name.ToString(), out var attributes))
            {
                invalid.Add($"{Path.GetFileName(file)}: unsupported element {element.Name}");
                continue;
            }
            invalid.AddRange(element.Attributes()
                .Where(attribute => !attributes.Contains(attribute.Name.ToString(), StringComparer.Ordinal))
                .Select(attribute => $"{Path.GetFileName(file)}: {element.Name}.{attribute.Name}"));
        }
        Assert.Empty(invalid.Distinct());
    }

    [Fact]
    public void Player_layout_contains_stats_tab_table_and_column_navigation()
    {
        var repository = FindRepository();
        var path = Path.Combine(repository, "game-plugin", "Features", "InGameMenu", "resources", "panorama", "layout", "custom_game", "caoren_player_menu.vxml");
        var doc = XDocument.Load(path);
        var ids = doc.Descendants().Attributes("id").Select(attribute => attribute.Value).ToHashSet();

        Assert.Contains("player_stats_open", ids);
        Assert.Contains("player_stats", ids);
        Assert.Contains("player_stats_prev", ids);
        Assert.Contains("player_stats_next", ids);
        for (var i = 0; i < 4; i++) Assert.Contains($"player_stats_header_{i}", ids);
        for (var i = 0; i < 10; i++) Assert.Contains($"player_stats_row_{i}", ids);
    }

    [Fact]
    public void Menu_click_rolls_back_to_previously_audible_native_event()
    {
        var click = Assert.Single(new CaorenAudioService().Events, item => item.Id == "menu.click");
        Assert.True(click.NativeEvent);
        Assert.Equal("UIPanorama.submenu_select", click.Source);
        Assert.Contains("比例音量未验收", click.DisplayName);
        Assert.Equal(CaorenAudioChannel.Effect, click.Channel);
        Assert.False(click.Loop);
    }
    [Theory]
    [InlineData(1, "0.003")]
    [InlineData(25, "0.075")]
    [InlineData(50, "0.15")]
    [InlineData(100, "0.3")]
    public void Asset_backend_command_formatting_keeps_decimal_volume(int personal, string expected)
    {
        var command = CaorenAudioPolicy.ClientPlayCommand("sounds/ui/panorama/submenu_select_01.vsnd_c", CaorenAudioPolicy.Volume(personal, 0.3f));
        Assert.Equal($"playvol \"sounds/ui/panorama/submenu_select_01.vsnd_c\" {expected}", command);
    }
    [Fact]
    public void Directory_and_trail_use_stable_rows_without_renaming_click_targets()
    {
        var assets = Path.Combine(FindRepository(), "game-plugin", "Features", "InGameMenu", "resources", "panorama");
        XDocument Layout(string name) => XDocument.Load(Path.Combine(assets, "layout", "custom_game", name + ".vxml"));
        var admin = Layout("caoren_admin_menu");
        var directory = admin.Descendants().Single(e => (string?)e.Attribute("id") == "admin_categories");
        var rows = directory.Elements("Panel").ToArray();
        Assert.Equal(2, rows.Length);
        Assert.All(rows, row => Assert.Equal("DirectoryRow", (string?)row.Attribute("class")));
        Assert.Equal(new[] { "admin_players_open", "shortcut_equipment", "shortcut_match", "admin_communications_open" },
            rows[0].Descendants("Button").Select(e => (string?)e.Attribute("id")));
        Assert.Equal(new[] { "admin_server_open", "admin_ability_open", "admin_random_open" },
            rows[1].Descendants("Button").Select(e => (string?)e.Attribute("id")));

        foreach (var layout in new[] { admin, Layout("caoren_player_menu") })
        {
            var trail = layout.Descendants("Panel").Single(e => (string?)e.Attribute("class") == "MenuTrail");
            Assert.DoesNotContain(trail.Descendants("Panel"), e => ((string?)e.Attribute("class"))?.Contains("CaorenHoverHint") == true);
            Assert.Equal(Enumerable.Range(0, 6).Select(i => "trail_up_" + i),
                trail.Descendants("Button").Select(e => (string?)e.Attribute("id")));
            Assert.Equal("TrailCurrent", (string?)trail.Elements().Last().Attribute("class"));
            Assert.Equal("false", (string?)trail.Elements().Last().Attribute("hittest"));
            Assert.All(layout.Descendants("Panel").Where(e => (string?)e.Attribute("class") == "CaorenNumberSteps"), stepper =>
            {
                Assert.Equal(new[] { "Panel", "Panel", "Label", "Panel", "Panel" }, stepper.Elements().Select(e => e.Name.LocalName));
                Assert.Equal("false", (string?)stepper.Element("Label")?.Attribute("hittest"));
            });
        }
        var styles = File.ReadAllText(Path.Combine(assets, "styles", "custom_game", "caoren_compact_menus.vcss"));
        Assert.Contains(".MenuCategories.Directory { flow-children: down;", styles);
        Assert.Contains(".DirectoryRow { width: 100%; height: 46px; flow-children: right;", styles);
        var equipment = admin.Descendants("Panel").Single(e => (string?)e.Attribute("id") == "equipment_operations");
        Assert.Equal(5, equipment.Elements("Panel").Count());
        Assert.All(equipment.Elements("Panel"), host =>
            Assert.Equal("CaorenMenuButton CategoryTab", (string?)Assert.Single(host.Elements()).Attribute("class")));
        Assert.Equal(new[] { "shortcut_give", "shortcut_health", "shortcut_loadout", "shortcut_cap", "admin_manage_equipment" },
            equipment.Descendants("Button").Select(e => (string?)e.Attribute("id")));
        Assert.Contains(".EquipmentOperations .CategoryTabHost { width: 17%;", styles);
        Assert.Contains(".EquipmentOperations .EquipmentToolHost { width: 30%;", styles);
        Assert.Contains(".MenuTrail { width: 100%; height: 38px; flow-children: right;", styles);
        Assert.Contains(".CaorenSettings .TrailLinkHost { width: 106px;", styles);
        Assert.Contains(".CaorenSettings .TrailCurrent { width: fill-parent-flow(1);", styles);
        Assert.Contains(".CaorenSettings.StandardMenuFrame.ContentRichMenu { width: 930px; height: 680px;", styles);
        Assert.DoesNotContain(".TrailLinkHost .CaorenHoverHint", styles);
    }

    [Fact]
    public void Sibling_navigation_is_outside_page_content_on_admin_player_and_vote_layouts()
    {
        var layouts = Path.Combine(FindRepository(), "game-plugin", "Features", "InGameMenu", "resources", "panorama", "layout", "custom_game");
        XDocument Layout(string name) => XDocument.Load(Path.Combine(layouts, $"caoren_{name}.vxml"));
        static XElement ById(XDocument doc, string id) => doc.Descendants().Single(e => (string?)e.Attribute("id") == id);
        var admin = Layout("admin_menu");
        foreach (var id in new[] { "admin_categories", "equipment_operations", "trail_up_0" })
            Assert.DoesNotContain(ById(admin, id).Ancestors(), e => ((string?)e.Attribute("class"))?.Contains("CaorenMenuSection") == true);
        var categories = ById(admin, "admin_categories");
        foreach (var id in new[] { "shortcut_equipment", "shortcut_match", "admin_players_open",
                     "admin_communications_open", "admin_server_open", "admin_ability_open", "admin_random_open" })
            Assert.Contains(categories, ById(admin, id).Ancestors());
        foreach (var id in new[] { "admin_broadcast_open", "admin_vote_open", "admin_audio_open" })
            Assert.Contains(ById(admin, "admin_group_communications"), ById(admin, id).Ancestors());
        var player = Layout("player_menu");
        var vote = Layout("vote");
        foreach (var id in new[] { "player_home_open", "player_commands_open", "player_stats_open", "player_random_open", "player_settings_open" })
        {
            Assert.DoesNotContain(ById(player, id).Ancestors(), e => ((string?)e.Attribute("class"))?.Contains("CaorenMenuSection") == true);
            Assert.Contains(ById(vote, "vote_player_tabs"), ById(vote, id).Ancestors());
        }
        foreach (var layout in new[] { player, vote })
            Assert.DoesNotContain(layout.Descendants(), e => (string?)e.Attribute("id") is "player_guide_open" or "player_open_guide");
        var home = ById(player, "player_home");
        foreach (var quickAction in new[] { "player_home_random", "player_home_chaos", "player_home_vote", "player_home_minigames" })
            Assert.Contains(home, ById(player, quickAction).Ancestors());
    }

    private static string FindRepository()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
            if (Directory.Exists(Path.Combine(directory.FullName, "game-plugin", "Features", "InGameMenu", "resources"))) return directory.FullName;
        throw new DirectoryNotFoundException("Menu resource root not found.");
    }
}
