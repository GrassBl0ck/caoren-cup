using CaorenCup.Contracts;
using CaorenCup.Features.InGameMenu;
using CaorenCup.Gamemodes.Random;
using Xunit;
using System.Xml.Linq;

namespace CaorenCup.GamePlugin.Tests;
public sealed class RandomMenuTests
{
    [Fact]
    public void Active_replacement_has_two_rows_of_two_independent_buttons_and_a_separate_skip_entry()
    {
        var root = FindResourceRoot();
        var doc = XDocument.Load(Path.Combine(root, "layout", "custom_game", "caoren_player_menu.vxml"));
        var replace = doc.Descendants("Panel").Single(panel => (string?)panel.Attribute("id") == "random_replacement_panel");
        var rows = replace.Elements("Panel").ToArray();
        Assert.Equal(2, rows.Length);
        Assert.All(rows, row => Assert.Equal(2, row.Descendants("Button").Count()));
        Assert.Equal(Enumerable.Range(1, 4).Select(i => $"random_discard_{i}"),
            replace.Descendants("Button").Select(button => (string?)button.Attribute("id")));
        Assert.DoesNotContain(replace.Descendants("Button"), button => (string?)button.Attribute("id") == "random_skip");
        Assert.Single(doc.Descendants("Button"), button => (string?)button.Attribute("id") == "random_skip");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Purchase_feedback_shows_awarded_level_and_only_closes_after_success(bool success)
    {
        var events = new List<string>();
        var awarded = RandomCatalog.Cards.Single(card => card.Key == "extra_jump").View(2);
        var result = new GameModeResult(success, success ? "升级成功" : "页面已更新，请重新选择。");
        var closed = RandomMenuPresentation.FinishPurchase(result, awarded,
            message => CaorenCupChat.Send(message, CaorenCupChatAudience.Private, events.Add), () => events.Add("close"));
        Assert.Equal(success, closed);
        Assert.Equal(CaorenCupChat.FormatPrivateMessage(result.Message), events[0]);
        if (!success)
        {
            Assert.Single(events);
            return;
        }
        Assert.Equal("close", events[^1]);
        Assert.Equal(3, events.Count);
        var visible = events[1].Replace("\x01", "").Replace("\x0B", "");
        Assert.Equal(CaorenCupChat.FormatPrivateMessage(awarded.DetailedDescription).Replace("\x01", ""), visible);
        Assert.Contains("额外 2 次空中跳", visible);
        Assert.Contains("\x0B" + "2" + "\x01" + " 次", events[1]);
        Assert.DoesNotContain("1 次空中跳", visible);
        Assert.DoesNotContain("3 次空中跳", visible);
    }

    [Fact]
    public void Refund_is_displayed_as_a_gain_and_first_purchase_keeps_the_menu_open()
    {
        var messages = new List<string>();
        var closed = RandomMenuPresentation.FinishPurchase(GameModeResult.Ok("购买成功"),
            RandomCatalog.Cards[0].View(1), messages.Add, () => throw new InvalidOperationException(),
            closeAfterPurchase: false);
        Assert.False(closed);
        Assert.Single(messages);
        Assert.Equal("+3", RandomMenuPresentation.PriceLabel(-3));
        Assert.Equal("点击选择 · 返3券", RandomMenuPresentation.SelectAction(-3));
        Assert.Equal("点击选择 · 免费", RandomMenuPresentation.SelectAction(0));
    }

    [Fact]
    public void Draft_only_shows_the_card_summary()
    {
        var card = RandomCatalog.Cards[0].View(2);
        var description = RandomMenuPresentation.OfferDescription(card, []);
        Assert.Equal(card.SimpleDescription, description);
        Assert.DoesNotContain("20点", description);
    }

    [Theory]
    [InlineData("smoke_haste", "smoke_train", "让你加速")]
    [InlineData("smoke_regen", "smoke_train", "恢复生命")]
    [InlineData("smoke_train", "smoke_haste", "触发烟中急行")]
    [InlineData("smoke_train", "smoke_regen", "触发烟中休整")]
    public void Smoke_offers_explain_synergy_only_with_an_owned_partner(string offer, string partner, string expected)
    {
        RandomBuffView Card(string key) => RandomCatalog.Cards.Single(card => card.Key == key).View(1);
        var card = Card(offer);
        Assert.Equal(card.SimpleDescription, RandomMenuPresentation.OfferDescription(card, [Card("soft_landing")]));
        var withPartner = RandomMenuPresentation.OfferDescription(card, [Card(partner)]);
        Assert.StartsWith(card.SimpleDescription, withPartner);
        Assert.Contains(expected, withPartner);
    }

    [Theory]
    [InlineData(1, "快速突进")]
    [InlineData(2, "快速突进-2级")]
    [InlineData(3, "快速突进-3级")]
    public void Card_title_only_adds_the_current_or_target_level_after_the_base_level(int level, string expected)
    {
        Assert.Equal(expected, RandomMenuPresentation.CardTitle(RandomCatalog.Find(RandomCatalog.QuickDash)!.View(level)));
    }

    [Theory]
    [InlineData("远攻", "rb_category_ranged")]
    [InlineData("近战", "rb_category_melee")]
    [InlineData("防御", "rb_category_defense")]
    [InlineData("机动", "rb_category_mobility")]
    [InlineData("资源", "rb_category_resources")]
    [InlineData("魔法", "rb_category_magic")]
    [InlineData("控场", "rb_category_control")]
    public void Categories_map_to_the_approved_icon_names(string category, string icon) =>
        Assert.Equal(icon, RandomMenuPresentation.CategoryIcon(category));

    [Fact]
    public void Player_layout_keeps_collection_tabs_outside_the_three_card_actions()
    {
        var root = FindResourceRoot();
        var document = XDocument.Load(Path.Combine(root, "layout", "custom_game", "caoren_player_menu.vxml"));
        XElement ById(string id) => document.Descendants().Single(e => (string?)e.Attribute("id") == id);
        var list = ById("random_list");
        Assert.Equal(3, list.Elements("Panel").Count(e => ((string?)e.Attribute("id"))?.StartsWith("random_buy_") == true));
        for (var i = 0; i < 3; i++)
        {
            var host = ById("random_buy_" + i + "_host");
            var card = ById("random_buy_" + i);
            Assert.Equal(list, host.Parent);
            Assert.Equal(host, card.Parent);
            Assert.Equal("Button", card.Name.LocalName);
            Assert.Empty(card.Descendants("Button"));
            var face = ById("random_face_" + i);
            var cardContent = face.Elements("Panel").Single(e => (string?)e.Attribute("class") == "RbCardContent");
            Assert.Contains(card, face.Ancestors());
            var primary = ById($"random_offer_art_{i}_primary");
            var scope = ById($"random_offer_art_{i}_scope");
            var secondary = ById($"random_offer_art_{i}_secondary");
            Assert.Equal(cardContent, primary.Parent?.Parent);
            Assert.Equal(primary.Parent, scope.Parent);
            Assert.Equal(primary.Parent, secondary.Parent);
            Assert.DoesNotContain("RbHasSecondary", (string)secondary.Attribute("class")!);
            Assert.All(primary.Parent!.Elements(), e => Assert.Equal("false", (string?)e.Attribute("hittest")));
            Assert.Contains(cardContent.Elements("Label"), e => (string?)e.Attribute("text") == $"{{s:random_card_category{i}}}");
            Assert.DoesNotContain(cardContent.Descendants(), e => (string?)e.Attribute("class") == "CaorenRandomCardCorners");
            Assert.Contains(cardContent.Elements("Panel"), e => (string?)e.Attribute("class") == "CaorenRandomCardDescriptionScroll RbDefault");
            Assert.Contains(cardContent.Elements("Panel"), e => (string?)e.Attribute("class") == "CaorenRandomOfferText RbOfferOnly");
            var price = cardContent.Descendants("Label").Single(e => (string?)e.Attribute("text") == "{s:random_offer_price" + i + "}");
            Assert.Equal(cardContent, price.Parent?.Parent);
            Assert.Contains(price.Parent!.Elements("Image"), icon =>
                (string?)icon.Attribute("src") == "s2r://panorama/images/custom_game/random_coupon.vsvg");
            Assert.Equal("false", (string?)price.Attribute("hittest"));
            Assert.DoesNotContain(cardContent.Descendants("Label"), label => ((string?)label.Attribute("text"))?.Contains("random_offer_purchase_hint") == true);
            var actions = ById("random_offer_actions_" + i);
            Assert.Equal("random_lock_bar", (string?)actions.Parent?.Attribute("id"));
            Assert.Contains(actions, ById("random_lock_" + i).Ancestors());
            foreach (var command in new[] { "prev", "next" })
            {
                var pageButton = ById($"random_offer_{command}_{i}");
                Assert.Equal(actions, pageButton.Parent);
                Assert.Empty(pageButton.Ancestors("Button"));
            }
            Assert.DoesNotContain(card.Descendants("Label"), e => ((string?)e.Attribute("text"))?.Contains("random_card_meta") == true || ((string?)e.Attribute("text"))?.Contains("random_card_level") == true);
        }
        var footer = ById("random_footer");
        Assert.Equal(4, footer.Elements("Panel").Count());
        foreach (var id in new[] { "random_reroll", "random_exchange", "random_undo_latest", "random_directed" })
            Assert.Contains(footer, ById(id).Ancestors());
        Assert.DoesNotContain(document.Descendants("Button"), e => (string?)e.Attribute("id") == "random_toggle");
        foreach (var (id, title) in new[] { ("random_reroll", "重抽卡牌"), ("random_exchange", "兑换强化券") })
        {
            var button = ById(id);
            Assert.Equal("Button", button.Name.LocalName);
            Assert.Equal("CaorenMenuButton CaorenRandomAction RbTradeTile", (string?)button.Attribute("class"));
            Assert.Equal(title, (string?)button.Element("Label")?.Attribute("text"));
            var price = Assert.Single(button.Elements("Panel"));
            Assert.Equal("RbTradePrice", (string?)price.Attribute("class"));
            Assert.Equal("{s:" + id + "_cost}", (string?)price.Element("Label")?.Attribute("text"));
            Assert.All(button.Descendants(), element => Assert.Equal("false", (string?)element.Attribute("hittest")));
        }
        Assert.Equal(3, ById("random_base_upgrades").Elements("Button").Count());
        var owned = ById("random_owned_grid");
        Assert.True(owned.Descendants("Button").Count() >= RandomCatalog.Cards.Count);
        Assert.All(owned.Descendants("Button"), card =>
            Assert.StartsWith("random_owned_item_", (string)card.Attribute("id")!));
        var nav = ById("random_collection_nav");
        Assert.DoesNotContain("Hidden", (string?)nav.Attribute("class") ?? "");
        foreach (var id in new[] { "random_offers", "random_owned", "random_overview", "random_skip" })
            Assert.Contains(nav, ById(id).Ancestors());
        var header = ById("player_random").Elements().Single(e => (string?)e.Attribute("class") == "CaorenRandomHeader");
        Assert.DoesNotContain(header.Descendants("Label"), label => (string?)label.Attribute("text") == "选一张强化");
        Assert.Contains(header.Descendants("Label"), label => (string?)label.Attribute("text") == "{s:random_balance}");
        Assert.Equal("{s:random_status}", (string?)ById("random_status_hint").Attribute("text"));
        Assert.Equal(ById("player_exit_host"), ById("player_exit").Parent);
        Assert.Equal("强化三选一", (string?)ById("random_offers").Element("Label")?.Attribute("text"));
        var style = File.ReadAllText(Path.Combine(root, "styles", "custom_game", "caoren_player_menu.vcss"));
        Assert.Matches(@"\.RbBaseTile\s*\{[^}]*height:\s*fit-children;", style);
        Assert.Matches(@"\.RbBasePrice\s*\{[^}]*height:\s*28px;", style);
        Assert.Contains(".CaorenRandomList { width: 100%; height: 520px; flow-children: right; }", style);
        Assert.Contains("overflow: squish scroll", style);
        Assert.DoesNotContain("text-overflow: ellipsis", style);
        foreach (var quality in RandomMenuPresentation.QualityCodes)
        {
            Assert.Contains(".CaorenRandomCard.RandomQuality" + quality + " { background-color:", style);
            Assert.Contains(".CaorenRandomDetail.RandomQuality" + quality + " { background-color:", style);
        }
        Assert.DoesNotContain(ById("random_detail_panel").Descendants("Label"), e => ((string?)e.Attribute("text"))?.Contains("random_detail_quality") == true);
        Assert.Contains("width: 76px; height: 76px", style);
        Assert.Contains("width: 38px; height: 38px", style);
        Assert.Contains("width: 20px; height: 20px", style);
        Assert.Contains(".RbCategoryArt .RbCategorySecondary { visibility: collapse; }", style);
        Assert.Contains(".RbCategoryArt .RbCategorySecondary.RbHasSecondary { visibility: visible; }", style);
        Assert.DoesNotContain("CaorenRandomIconHost", style);
        Assert.DoesNotContain("TEMPORARY bounded rendering probe", style);
        Assert.DoesNotContain("Temporary local diagnostic", style);
    }

    [Fact]
    public void Motion_cells_remain_inside_the_purchase_button_and_control_a_single_passive_face()
    {
        var root = FindResourceRoot();
        var layout = XDocument.Load(Path.Combine(root, "layout", "custom_game", "caoren_player_menu.vxml"));
        var style = File.ReadAllText(Path.Combine(root, "styles", "custom_game", "caoren_player_menu.vcss"));
        for (var slot = 0; slot < 3; slot++)
        {
            var face = layout.Descendants("Panel").Single(e => (string?)e.Attribute("id") == $"random_face_{slot}");
            var button = Assert.Single(face.Ancestors("Button"));
            Assert.Equal($"random_buy_{slot}", (string?)button.Attribute("id"));
            Assert.Equal("false", (string?)face.Attribute("hittest"));
            Assert.Equal(6, face.Elements().Count(e => ((string?)e.Attribute("class"))?.StartsWith("RbSpark ") == true));
            Assert.DoesNotContain(face.Elements("Panel"), panel =>
                (string?)panel.Attribute("class") is "RbMetalFrame" or "RbInnerFrame");
            foreach (var layer in new[] { "RbMaterial", "RbRail RbRailTop", "RbRail RbRailBottom", "RbGlare", "RbScan" })
            {
                var decoration = Assert.Single(face.Elements("Panel"), element => (string?)element.Attribute("class") == layer);
                Assert.Equal("false", (string?)decoration.Attribute("hittest"));
            }
            var tracks = face.Ancestors("Panel").Reverse()
                .Where(e => ((string?)e.Attribute("class"))?.StartsWith("RbTrack ") == true).ToList();
            Assert.Equal(25, tracks.Count);
            for (var index = 0; index < tracks.Count; index++)
            {
                var row = index / 5;
                var column = index % 5;
                var cell = tracks[index].Elements().First();
                Assert.Equal($"RbTrack RbZone{index + 1}", (string?)tracks[index].Attribute("class"));
                Assert.Equal($"RbSensor RbCol{column} RbRow{row}", (string?)cell.Attribute("class"));
                Assert.Equal("true", (string?)cell.Attribute("hittest"));
                Assert.Contains($".RbZone{index + 1}:hover .CaorenRandomCard {{ transform: rotateX({20 - 10 * row}deg) rotateY({5 * column - 10}deg);", style);
            }
        }
    }

    [Fact]
    public void Silhouettes_use_path_fill_and_curves_supported_by_the_cs2_renderer()
    {
        var root = FindResourceRoot();
        foreach (var icon in new[] { "attack", "defense", "mobility", "tactics", "supply", "personal", "team" })
        {
            var svg = XDocument.Load(Path.Combine(root, "images", "custom_game", "random_" + icon + ".svg"));
            var paths = svg.Descendants().Where(e => e.Name.LocalName == "path").ToList();
            Assert.NotEmpty(paths);
            foreach (var path in paths)
            {
                // resourcecompiler accepts Q, but the actual CS2 renderer rejects it.
                Assert.DoesNotMatch("[Qq]", (string?)path.Attribute("d") ?? "");
                Assert.Equal("#e6e6e6", (string?)path.Attribute("fill"));
            }
        }
    }

    private static string FindResourceRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var path = Path.Combine(directory.FullName, "game-plugin", "Features", "InGameMenu", "resources", "panorama");
            if (Directory.Exists(path)) return path;
        }
        throw new DirectoryNotFoundException("找不到菜单资源目录。");
    }

    [Fact]
    public void Compact_offer_pages_fit_short_rows_without_dropping_any_description()
    {
        var description = string.Concat(Enumerable.Repeat("测试完整描述😀", 18));
        var pages = RandomMenuPresentation.OfferDescriptionPages(description);
        Assert.True(pages.Count > 1);
        Assert.Equal(description, string.Concat(pages).Replace("\n", ""));
        Assert.All(pages, page =>
        {
            var lines = page.Split('\n');
            Assert.InRange(lines.Length, 1, 7);
            Assert.All(lines, line => Assert.InRange(new System.Globalization.StringInfo(line).LengthInTextElements, 1, 12));
        });
    }

    [Fact]
    public void Guide_layout_has_a_collapsible_heading_and_text_slot_for_every_line()
    {
        var doc = XDocument.Load(Path.Combine(FindResourceRoot(), "layout", "custom_game", "caoren_first_round_guide.vxml"));
        var dialog = Assert.Single(doc.Descendants("Panel"), p => (string?)p.Attribute("id") == "dialog");
        Assert.DoesNotContain("StandardMenuFrame", (string)dialog.Attribute("class")!);
        var rows = dialog.Descendants("Panel").Where(p => ((string?)p.Attribute("id"))?.StartsWith("guide_line_") == true).ToArray();
        Assert.Equal(CaorenCupInGameMenuPlugin.GuideLineSlots, rows.Length);
        Assert.All(CaorenCupInGameMenuPlugin.FirstRoundGuideCopy.Values, copy =>
            Assert.InRange(copy.Lines.Length, 1, rows.Length));
        for (int i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            Assert.Equal($"guide_line_{i}", (string?)row.Attribute("id"));
            Assert.Contains("Hidden", (string)row.Attribute("class")!);
            var heading = Assert.Single(row.Elements("Label"));
            Assert.Equal($"guide_heading_{i}", (string?)heading.Attribute("id"));
            Assert.Contains("Hidden", (string)heading.Attribute("class")!);
            Assert.Equal(new[] { $"{{s:guide_heading_{i}}}", $"{{s:guide_key_{i}}}", $"{{s:guide_text_{i}}}" },
                row.Descendants("Label").Select(label => (string?)label.Attribute("text")));
        }
    }

    [Fact]
    public void Undercover_scoreboard_pins_the_header_and_colors_only_signed_points()
    {
        var doc = XDocument.Load(Path.Combine(FindResourceRoot(), "layout", "custom_game", "caoren_first_round_guide.vxml"));
        var table = Assert.Single(doc.Descendants("Panel"), p => (string?)p.Attribute("id") == "guide_scores");
        Assert.Contains("Hidden", (string)table.Attribute("class")!);
        var header = Assert.Single(doc.Descendants("Panel"), p => (string?)p.Attribute("id") == "guide_score_header");
        var scroll = Assert.Single(table.Ancestors("Panel"), p => (string?)p.Attribute("class") == "GuideScroll");
        Assert.Same(header, scroll.ElementsBeforeSelf().Last());
        Assert.Equal("GuideScrollEnd", (string?)scroll.Elements().Last().Attribute("class"));
        Assert.Equal("GuideActions", (string?)scroll.ElementsAfterSelf().First().Attribute("class"));
        Assert.Contains("Hidden", (string)header.Attribute("class")!);
        var headerRow = Assert.Single(header.Elements("Panel"));
        Assert.Contains("ScoreRow", (string)headerRow.Attribute("class")!);
        Assert.Equal(new[] { "计分项目", "士兵", "卧底", "侦探" },
            headerRow.Elements("Label").Select(cell => (string?)cell.Attribute("text")));
        Assert.Contains(scroll.Descendants("Label"), e => (string?)e.Attribute("text") == "{s:guide_scroll_hint}");
        var rows = table.Elements("Panel").ToArray();
        Assert.Equal(14, rows.Length);
        foreach (var row in rows)
        {
            var cells = row.Elements("Label").ToArray();
            Assert.Equal(4, cells.Length);
            foreach (var cell in cells.Skip(1))
            {
                var value = (string)cell.Attribute("text")!;
                var classes = ((string)cell.Attribute("class")!).Split(' ');
                Assert.Equal(value.StartsWith('+'), classes.Contains("ScoreGain"));
                Assert.Equal(value.StartsWith('-'), classes.Contains("ScoreLoss"));
                Assert.Equal(value == "—", classes.Contains("ScoreEmpty"));
            }
        }
        Assert.Contains(table.Elements("Label"), e => ((string)e.Attribute("text")!).Contains("25、45、65 分"));
    }

    [Fact]
    public void Every_catalog_level_fits_in_one_card_page_without_optional_synergy_text()
    {
        foreach (var card in RandomCatalog.Cards)
        for (var level = 1; level <= card.MaxLevel; level++)
        {
            var description = RandomMenuPresentation.OfferDescription(card.View(level), []);
            var page = Assert.Single(RandomMenuPresentation.OfferDescriptionPages(description));
            Assert.Equal(description.Replace("\n", ""), page.Replace("\n", ""));
        }
    }

    [Fact]
    public void Card_wrapping_keeps_a_decimal_and_its_unit_together()
    {
        var text = new string('测', 10) + "0.5秒内恢复";
        var page = Assert.Single(RandomMenuPresentation.OfferDescriptionPages(text));
        Assert.Contains("\n0.5秒", page);
        Assert.Equal(text, page.Replace("\n", ""));
    }

    [Fact]
    public void Overview_counts_only_primary_categories_and_only_one_copy_of_an_upgraded_card()
    {
        var medic = RandomCatalog.Find("friendly_medic")!;
        var pearl = RandomCatalog.Find(RandomCatalog.EnderPearl)!;
        var cards = new[] { medic.View(1), medic.View(3), pearl.View(1) };
        var qualities = RandomMenuPresentation.CountQualities(cards);
        var counts = RandomMenuPresentation.CountCategories(cards);

        Assert.Equal(5, qualities.Count);
        Assert.Equal(1, qualities["B"]);
        Assert.Equal(1, qualities["S"]);
        Assert.Equal(7, counts.Count);
        Assert.Equal(2, counts.Values.Sum());
        Assert.Equal(1, counts["防御"]);
        Assert.Equal(1, counts["魔法"]);
        Assert.Equal(0, counts["机动"]);
    }

    [Fact]
    public void All_seven_category_symbols_and_both_scope_symbols_have_native_resource_sources()
    {
        var root = FindResourceRoot();
        var style = File.ReadAllText(Path.Combine(root, "styles", "custom_game", "caoren_buff_icons.vcss"));
        var icons = RandomMenuPresentation.Categories.Select(RandomMenuPresentation.CategoryIcon).Concat(
            [RandomMenuPresentation.ScopeIcon("个人"), RandomMenuPresentation.ScopeIcon("团队")]).ToArray();
        Assert.Equal("rb_scope_personal", icons[^2]);
        Assert.Equal("rb_scope_team", icons[^1]);
        Assert.Equal(9, icons.Distinct().Count());
        foreach (var icon in icons)
        {
            Assert.Contains($".Icon_{icon} ", style);
            Assert.Contains($"s2r://panorama/images/custom_game/{icon}.vsvg", style);
            var document = XDocument.Load(Path.Combine(root, "images", "custom_game", icon + ".svg"));
            Assert.Equal("svg", document.Root!.Name.LocalName);
            Assert.NotEmpty(document.Root.Elements());
        }

        var layout = XDocument.Load(Path.Combine(root, "layout", "custom_game", "caoren_player_menu.vxml"));
        Assert.Equal(7, layout.Descendants("Label").Count(e => ((string?)e.Attribute("text"))?.StartsWith("{s:random_category_count") == true));
        foreach (var surface in new[] { "random_detail_art", "random_owned_art_0", "random_owned_art_79" })
        foreach (var slot in new[] { "primary", "scope", "secondary" })
            Assert.Single(layout.Descendants("Panel"), e => (string?)e.Attribute("id") == surface + "_" + slot);
    }
    [Fact] public void Details_are_paginated_without_losing_text_or_splitting_unicode()
    {
        var text=string.Concat(Enumerable.Repeat("换弹售后😀",100));
        var pages=RandomMenuPresentation.DescriptionPages(text);
        Assert.True(pages.Count>1);Assert.All(pages,p=>Assert.True(p.Split('\n').Length<=7));
        Assert.Equal(text,string.Concat(pages).Replace("\n",""));
    }
    [Fact] public void Player_descriptions_use_concrete_round_caps_and_omit_redundant_rules()
    {
        foreach(var card in RandomCatalog.Cards)
        for (var level = 1; level <= card.MaxLevel; level++)
        {
            var view = card.View(level);
            foreach (var description in new[] { view.SimpleDescription, view.DetailedDescription })
            {
                Assert.DoesNotMatch("每回合限次|回合次数限制|(?<!不)限次数|弹药正常消耗|升级：", description);
                Assert.DoesNotMatch("无法抵挡炸弹|地图致死区域|其余伤害仍正常结算", description);
            }
        }
    }
}
