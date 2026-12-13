using System.Xml.Linq;
using CaorenCup.Contracts;
using CaorenCup.Features.InGameMenu;
using CounterStrikeSharp.API.Core;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class HudEffectsTests
{
    private static readonly VisualPlayer Viewer = new(3, 13, 23);

    private static VisualEffect Effect(string key, string state, float value = 0, float end = 12)
    {
        var chaos = char.IsUpper(key[0]);
        return new(chaos ? "chaos" : "random", chaos ? 20 : 10, key, state, "one",
            VisualPhase.Start, VisualAudience.Self, end, Viewer, Value: value);
    }

    private static IReadOnlyList<HudEffectItem> Show(params VisualEffect[] items) =>
        HudEffectsPresentation.Build(items, Viewer, 10, 10, 20);

    [Theory]
    [InlineData("death_insurance")]
    [InlineData("H05")]
    [InlineData("E07")]
    public void Short_shield_starts_and_expires_without_a_combat_card(string key)
    {
        var shield = Effect(key, "shield", end: 10.5f);
        var item = Assert.Single(Show(shield));
        Assert.Equal(("无敌", "0.5s", "rb_category_defense"), (item.Text, item.Clock, item.Icon));
        Assert.Equal("0.1s", Assert.Single(HudEffectsPresentation.Build([shield], Viewer, 10.49f, 10, 20)).Clock);
        Assert.Empty(HudEffectsPresentation.Build([shield], Viewer, 10.5f, 10, 20));
        Assert.Empty(Show(shield with { Phase = VisualPhase.End }));
    }

    [Fact]
    public void Old_round_wrong_life_reconnected_slot_and_world_are_excluded()
    {
        var cloak = Effect("shadow_cloak", "hidden");
        Assert.Empty(Show(cloak with { Round = 9 }, cloak with { Player = Viewer with { Controller = 42 } },
            cloak with { Player = Viewer with { Pawn = 24 } }, cloak with { Channel = VisualChannel.World },
            cloak with { Audience = VisualAudience.Scene }, cloak with { Player = null },
            cloak with { ExpiresAt = float.NaN }, cloak with { Value = float.PositiveInfinity },
            cloak with { Audience = VisualAudience.Team, Player = new VisualPlayer(8, 18, 28) }));
        Assert.Equal("隐身", Assert.Single(Show(cloak)).Text);
        Assert.Equal("已显形", Assert.Single(Show(cloak with { State = "reveal", Phase = VisualPhase.Pulse })).Text);
        Assert.Empty(HudEffectsPresentation.Build([cloak], Viewer, 10, 0, 20));
    }

    [Theory]
    [InlineData("H07")]
    [InlineData("death_return")]
    public void Waiting_is_private_to_a_controller_not_a_pawn(string key)
    {
        var wait = Effect(key, "wait") with { Player = Viewer with { Pawn = 0 } };
        Assert.Equal("等待返场", Assert.Single(Show(wait)).Text);
        Assert.Empty(Show(wait with { Player = Viewer }, wait with { Audience = VisualAudience.Team },
            wait with { Player = Viewer with { Controller = 18, Pawn = 0 } }));
    }

    [Fact]
    public void Invalid_hit_requires_a_confirmed_attacker_while_rules_are_always_non_targeted()
    {
        var hit = Effect("head_only", "blocked") with { Audience = VisualAudience.Attacker, Phase = VisualPhase.Pulse };
        Assert.Empty(Show(hit, hit with { Audience = VisualAudience.Self, VisibilityConfirmed = true }));
        Assert.Equal("身体命中无效", Assert.Single(Show(hit with { VisibilityConfirmed = true })).Text);
        Assert.Equal(["仅爆头有效", "仅腿脚有效", "身体×0.35"],
            Show(Effect("W05", "head_only"), Effect("W06", "legs_only"), Effect("W16", "body", .35f))
                .Select(item => item.Text));
    }

    [Fact]
    public void A_clock_is_not_a_settlement_and_a_new_stage_never_extends_the_previous_one()
    {
        var beat = Effect("H18", "next_damage", -15, 18);
        var radar = Effect("T08", "phase", 0, 17);
        var items = Show(beat, radar);
        Assert.Equal(["下次扣血", "雷达关闭"], items.Select(i => i.Text));
        Assert.Equal(["8.0s", "7.0s"], items.Select(i => i.Clock));
        var next = beat with { Phase = VisualPhase.Refresh, State = "next_heal", Value = 15, ExpiresAt = 26 };
        var settled = Effect("H18", "damage", -3, 18.35f) with { Phase = VisualPhase.Pulse };
        var switched = HudEffectsPresentation.Build([beat, radar, next, settled], Viewer, 18, 0, 20);
        Assert.Equal(["下次回血"], switched.Select(i => i.Text));
        Assert.Equal(["8.0s"], switched.Select(i => i.Clock));
        Assert.Empty(HudEffectsPresentation.Build([next], Viewer, 19, 0, 21));
    }

    [Theory]
    [InlineData("H08", "vulnerability", 0, "易伤+0%")]
    [InlineData("H08", "vulnerability", 24, "易伤+24%")]
    [InlineData("H13", "next_heal", 24, "下次回血")]
    [InlineData("H16", "next_damage", -12, "下次扣血")]
    [InlineData("M20", "gravity", -200, "上浮200")]
    [InlineData("M20", "gravity", 0, "零重力")]
    [InlineData("M20", "gravity", .001f, "下坠<0.01")]
    [InlineData("M24", "phase", 1040, "下坠1040")]
    [InlineData("W18", "phase", 60, "慢射60%")]
    [InlineData("W18", "phase", 160, "快射160%")]
    [InlineData("T08", "phase", 1, "雷达开启")]
    [InlineData("black_hole", "vortex", 2, "黑洞 2杀")]
    [InlineData("half_life", "halve", 0, "生命将折半")]
    [InlineData("first_strike", "attack", 0, "先手增伤")]
    [InlineData("first_strike", "vulnerable", 0, "先手易伤")]
    [InlineData("root_bomb", "root", 0, "定身")]
    [InlineData("earth_wall", "placed", 0, "掩体剩余")]
    [InlineData("E06", "regen", 0, "持续回血")]
    [InlineData("E08", "resist", 0, "药效减伤")]
    public void Timed_cues_use_the_actual_stage_and_server_deadline(string key, string state, float value, string text)
    {
        var item = Assert.Single(Show(Effect(key, state, value)));
        Assert.Equal(text, item.Text);
        Assert.Equal("2.0s", item.Clock);
    }

    [Fact]
    public void Stacked_effects_keep_distinct_shapes_and_merge_repeat_ticks()
    {
        var bleed = Effect("gun_bleed", "bleed");
        var refreshed = bleed with { Phase = VisualPhase.Refresh, Instance = "second", ExpiresAt = 17 };
        var smoke = Effect("toxic_smoke", "damage", -4) with { Phase = VisualPhase.Pulse };
        var items = Show(refreshed, bleed, smoke, smoke with { Instance = "duplicate" });
        Assert.Equal(["中毒", "流血"], items.Select(i => i.Text));
        Assert.Equal("7.0s", items[1].Clock);
        Assert.NotEqual(Assert.Single(Show(Effect("combat_overdrive", "overdrive"))).Icon,
            Assert.Single(Show(Effect("combat_overdrive", "weak"))).Icon);
        Assert.Equal(["无敌", "加速"], Show(Effect("H14", "shield"), Effect("H14", "speed")).Select(i => i.Text));
        Assert.Equal(["先手增伤", "先手易伤"], Show(Effect("first_strike", "attack"),
            Effect("first_strike", "vulnerable")).Select(i => i.Text));
    }

    [Theory]
    [InlineData("lifesteal", "heal")]
    [InlineData("H11", "heal")]
    [InlineData("comeback", "heal")]
    [InlineData("armor_buddy", "armor")]
    [InlineData("last_chance", "heal")]
    [InlineData("pocket_medkit", "heal")]
    [InlineData("E06", "heal")]
    [InlineData("H18", "damage")]
    [InlineData("H13", "heal")]
    [InlineData("extra_jump", "jump")]
    [InlineData("quick_dash", "dash")]
    [InlineData("chicken_growth", "growth")]
    [InlineData("knife_sprint", "speed")]
    [InlineData("M19", "bounce")]
    [InlineData("G12", "immune")]
    public void Ordinary_events_and_old_plugin_pulses_are_silent(string key, string state)
    {
        Assert.Empty(Show(Effect(key, state, 4) with { Phase = VisualPhase.Pulse, Audience = VisualAudience.Affected }));
    }

    [Theory]
    [InlineData("G03", "heal", "烟疗")]
    [InlineData("G10", "heal", "烟疗")]
    [InlineData("G04", "damage", "中毒")]
    [InlineData("toxic_smoke", "heal", "烟疗")]
    [InlineData("toxic_smoke", "damage", "中毒")]
    [InlineData("M18", "up", "被击飞")]
    [InlineData("quick_scrape", "up", "被击飞")]
    [InlineData("earth_wall", "preview", "掩体预览")]
    [InlineData("earth_wall", "invalid", "无法放置")]
    public void Cues_name_the_state_without_floating_numbers(string key, string state, string caption)
    {
        var item = Assert.Single(Show(Effect(key, state, 12) with { Phase = VisualPhase.Pulse }));
        Assert.Equal(caption, item.Text);
        Assert.Empty(item.Clock);
        AssertMask(item);
    }

    [Theory]
    [InlineData("G03", "heal", "smoke_plus", "SmokeHeal")]
    [InlineData("G10", "heal", "smoke_plus", "SmokeHeal")]
    [InlineData("G04", "damage", "smoke_poison", "SmokePoison")]
    [InlineData("toxic_smoke", "heal", "pocket_medkit", "Recovery")]
    [InlineData("toxic_smoke", "damage", "toxic_smoke", "Danger")]
    public void Smoke_symbols_change_only_for_dedicated_smokes(string key, string state, string icon, string tone)
    {
        var item = Assert.Single(Show(Effect(key, state) with { Phase = VisualPhase.Pulse }));
        Assert.Equal((icon, tone), (item.Icon, item.Tone));
        AssertMask(item);
    }

    private static void AssertMask(HudEffectItem item)
    {
        var root = Path.Combine(AppContext.BaseDirectory, "resources", "panorama");
        var dedicated = item.Icon is "smoke_plus" or "smoke_poison";
        var style = dedicated ? "caoren_hud_effects.vcss" : "caoren_buff_icons.vcss";
        var css = File.ReadAllText(Path.Combine(root, "styles", "custom_game", style));
        Assert.Contains(".Icon_" + item.Icon + " { opacity-mask:", css);
        if (!dedicated) return;
        var name = "caoren_" + item.Icon;
        Assert.Contains($"/images/custom_game/{name}.vsvg", css);
        var svg = XDocument.Load(Path.Combine(root, "images", "custom_game", name + ".svg"));
        Assert.Equal("svg", svg.Root?.Name.LocalName);
    }

    [Fact]
    public void Notice_overflow_preserves_critical_cues_and_cannot_grow_toward_crosshair()
    {
        var items = Show(Effect("W05", "head_only"), Effect("H13", "next_heal"),
            Effect("gun_bleed", "bleed"), Effect("root_bomb", "root"),
            Effect("death_insurance", "shield"), Effect("quick_scrape", "up"));
        Assert.Equal(3, HudEffectsPresentation.Capacity);
        Assert.Equal(["定身", "无敌", "被击飞"], items.Select(item => item.Text));
    }

    [Fact]
    public void Delta_paint_only_changes_clock_then_clears_on_end_and_repaints_on_reconnect()
    {
        var surface = new RecordingSurface();
        var view = new HudEffectsView(Viewer.Controller);
        var items = Show(Effect("H18", "next_damage"), Effect("W05", "head_only"));
        view.Show(surface, null!, items, false);
        Assert.Contains("dialog:EffectsVisible:True", surface.Changes);
        surface.Changes.Clear();
        view.Show(surface, null!, items, false);
        Assert.Empty(surface.Changes);
        view.Show(surface, null!, [items[0] with { Clock = "1.9s" }, items[1]], false);
        Assert.Equal("effect_0_clock:1.9s", Assert.Single(surface.Changes));
        surface.Changes.Clear();
        view.Show(surface, null!, Show(Effect("H18", "next_heal", 15, 11.9f), Effect("W05", "head_only")), false);
        Assert.Contains("effect_0_text:下次回血", surface.Changes);
        Assert.Contains("effect_0:Danger:False", surface.Changes);
        Assert.Contains("effect_0:Recovery:True", surface.Changes);
        Assert.DoesNotContain(surface.Changes, change => change.StartsWith("effect_1"));
        view.Hide(surface, null!, suspended: true);
        Assert.True(view.Active);
        Assert.Contains("dialog:EffectsVisible:False", surface.Changes);
        view.Show(surface, null!, [items[1]], true);
        Assert.Contains("dialog:LowerStrip:True", surface.Changes);
        Assert.Contains("effect_1:EffectVisible:False", surface.Changes);
        view.Hide(surface, null!);
        Assert.False(view.Active);
        surface.Changes.Clear();
        new HudEffectsView(42).Show(surface, null!, items, false);
        Assert.Contains("effect_1_text:仅爆头有效", surface.Changes);
    }

    [Theory]
    [InlineData(1440)]
    [InlineData(1920)]
    public void Transparent_layout_fits_above_blind_tiles_vote_notice_and_combat_replay(int width)
    {
        var root = Path.Combine(AppContext.BaseDirectory, "resources", "panorama");
        var layout = XDocument.Load(Path.Combine(root, "layout", "custom_game", "caoren_hud_effects.vxml"));
        Assert.All(layout.Descendants().Where(e => e.Name == "Panel" || e.Name == "Label"),
            e => Assert.Equal("false", e.Attribute("hittest")?.Value));
        Assert.Empty(layout.Descendants("Button"));
        var slots = layout.Descendants("Panel").Where(e => e.Attribute("class")?.Value == "Effect").ToList();
        Assert.Equal(HudEffectsPresentation.Capacity, slots.Count);
        for (var i = 0; i < slots.Count; i++)
        {
            var id = $"effect_{i}";
            Assert.Equal(id, slots[i].Attribute("id")?.Value);
            Assert.Equal(id + "_icon", slots[i].Element("Panel")?.Attribute("id")?.Value);
            Assert.Equal(["{s:" + id + "_text}", "{s:" + id + "_clock}"],
                slots[i].Elements("Label").Select(e => e.Attribute("text")?.Value));
        }
        var style = File.ReadAllText(Path.Combine(root, "styles", "custom_game", "caoren_hud_effects.vcss"));
        Assert.DoesNotContain("GainRise", style);
        Assert.DoesNotContain("EffectPulse", style);
        Assert.DoesNotContain(layout.Descendants("Panel"), p => p.Attribute("class")?.Value.Contains("GainLayer") == true);
        Assert.Contains("margin-top: 14%", style);
        Assert.Contains("height: 30px", style);
        Assert.Contains("max-width: 122px", style);
        var rows = slots.GroupBy(e => e.Parent).ToList();
        Assert.True(rows.Max(row => row.Count()) * (20 + 22 + 5 + 122 + 5 + 53) < width);
        Assert.True(1080 * .14 + rows.Count * 30 < 1080 * .26);
        Assert.False(HudEffectsPresentation.UseLowerStrip(CombatHudLayout.Default, false));
        var custom = CombatHudLayout.Default.WithPoint(CombatHudBar.Buffs, new HudPoint(50, 13));
        Assert.True(HudEffectsPresentation.UseLowerStrip(custom, false));
        Assert.False(HudEffectsPresentation.UseLowerStrip(custom, true));
    }

    private sealed class RecordingSurface : IMenuHudSurface
    {
        public List<string> Changes { get; } = [];
        public bool IsAlive => true;
        public void SetVariable(CCSPlayerController player, string name, string value) =>
            Changes.Add($"{name}:{value}");
        public void SetClass(CCSPlayerController player, string panelId, string className, bool enable) =>
            Changes.Add($"{panelId}:{className}:{enable}");
        public void SetInputCapture(CCSPlayerController player, bool enabled) => throw new InvalidOperationException();
        public void ReleaseInput(CCSPlayerController player) => throw new InvalidOperationException();
        public void EnsureEntity() => throw new InvalidOperationException();
        public void RemoveEntity() => throw new InvalidOperationException();
        public bool IsOurLayout(CCSCustomHudLayout layout) => false;
    }
}
