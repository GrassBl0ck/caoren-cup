using System.Xml.Linq;
using CaorenCup.Contracts;
using CaorenCup.Features.InGameMenu;
using CaorenCup.Gamemodes.Chaos;
using CaorenCup.Gamemodes.Random;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class EntertainmentHudTests
{
    private sealed class Surface : IRevealSurface
    {
        public RevealDraw? Draw;
        public readonly List<string> Events = [];
        public bool Prepare(RevealDraw draw) { Draw = draw; return true; }
        public bool AdvancePreparation(float now) => true;
        public void Show(bool compact) { }
        public void RefreshAudience(float now) { }
        public void LoadBatch(int batch) => Assert.Equal(0, batch);
        public void Spin(bool fast) => Events.Add("spin");
        public void PinBatch() => Events.Add("pin");
        public void Fold() => Events.Add("fold");
        public void Hide() => Events.Add("hide");
        public void Cue() { }
    }

    [Fact]
    public void Every_game_uses_the_same_draw_for_motion_chat_and_static_icon()
    {
        var rules = ChaosRules.Current;
        var pool = rules.Games.Select(ChaosPlugin.Card).Concat(rules.Modifiers.Select(ChaosPlugin.Card)).ToArray();
        var draft = new ChaosDraft(new(), new Random(290));
        var env = new DrawConditions(true, true, true, true, true, true, true, true, true);
        foreach (var game in rules.Games)
        {
            var pick = draft.Roll(game, env, 4);
            ChaosRule[] group = [ChaosPlugin.Card(game), .. pick.Items.Select(id => pool.Single(r => r.Id == id))];
            var surface = new Surface();
            var reveal = new ChaosReveal(surface, announced =>
            {
                Assert.Same(group, announced);
                surface.Events.Add("chat");
            }, Assert.Fail);
            reveal.Start(group, pool, 0, 15, new Random(29));
            var draw = surface.Draw!;
            Assert.True(draw.FullGame);
            Assert.Equal(pick.Actual, draw.Band);
            Assert.Equal(group.Select(g => g.Id), draw.Results.Select(c => c.Id));
            var strip = Assert.Single(draw.Strips);
            Assert.All(strip, tile => Assert.StartsWith("F", tile.Id));
            Assert.Equal(draw.Results[0], strip[RevealDraw.Stop]);
            Assert.Equal(game.Hint, draw.Results[0].Summary);
            for (int i = 0; i <= 180; i++) reveal.Tick(i / 12f);
            Assert.Equal(["spin", "pin", "chat", "fold", "hide"], surface.Events);
            Assert.False(reveal.Visible);
        }
    }

    [Fact]
    public void Role_swap_skips_redrawing_and_stopping_mid_spin_never_announces()
    {
        var rule = ChaosPlugin.Card(ChaosRules.Current.Games[4]);
        var surface = new Surface();
        var reveal = new ChaosReveal(surface, _ => surface.Events.Add("chat"), Assert.Fail);
        reveal.Start([rule], [rule], 0, 15, new Random(5), true);
        for (int i = 0; i < 100; i++) reveal.Tick(i / 10f);
        Assert.Equal(["pin", "chat", "fold", "hide"], surface.Events);
        surface.Events.Clear();
        reveal.Start([rule], [rule], 10, 15, new Random(5));
        reveal.Tick(10);
        reveal.Tick(11);
        reveal.Cancel();
        reveal.Tick(20);
        Assert.Equal(["spin", "hide"], surface.Events);
    }

    [Theory]
    [InlineData(300, 0.1875f)]
    [InlineData(400, 0.25f)]
    [InlineData(800, 0.5f)]
    public void Visible_blades_share_the_full_range_and_end_at_the_damage_boundary(int range, float seconds)
    {
        var flight = new BladeFlight(default, System.Numerics.Vector3.UnitX, range, range == 800);
        var lines = new List<BladeSegment>();
        var contacts = new List<BladeHit>();
        for (int i = 0; i < 4; i++)
            flight.Advance(BladeFlight.Speed * seconds / 4, (_, _) => new(1, default), [], lines.Add, contacts.Add);
        Assert.True(flight.Done);
        Assert.Equal(4, lines.Count);
        Assert.Equal(range, lines[^1].To.X);
        for (int i = 1; i < lines.Count; i++) Assert.Equal(lines[i - 1].To, lines[i].From);
        Assert.Empty(contacts);
    }

    [Fact]
    public void Turret_heat_ninja_stacks_and_ticket_follow_the_real_values()
    {
        var frame = new RouletteFrame();
        var turret = new BombRules.Turret();
        turret.Update(0, 0, true, false);
        frame.Turret(turret, .75);
        Assert.Equal(.5, frame.Meter);
        turret.Update(1.5, 0, true, false);
        turret.Update(5.5, 4, true, true);
        frame.Turret(turret, 5.5);
        Assert.Equal(.8, frame.Meter, 3);
        Assert.Equal("Danger", frame.Tone);
        turret.Update(6.5, 1, true, true);
        var hot = new RouletteFrame();
        hot.Turret(turret, 6.5);
        Assert.Contains("过热", hot.Left);
        Assert.Equal(-1, hot.Meter);
        var ninja = new RouletteFrame();
        foreach (var (level, tone) in new[] { (0, ""), (1, "Blue"), (2, "Violet"), (3, "Gold") })
        {
            ninja.Ninja(level);
            Assert.Equal(tone, ninja.Tone);
            Assert.Equal(level, ninja.Stacks);
        }
        var ticket = new RouletteFrame();
        ticket.Ticket(4, "鼠标5");
        Assert.Equal(.5, ticket.Meter);
        Assert.Equal("[鼠标5]   传送", ticket.Right);
    }

    [Fact]
    public void Oxygen_display_uses_actual_health_delta_even_for_blast_gaps()
    {
        var frame = new RouletteFrame();
        frame.Air(BombRules.OxygenDelta(0, false));
        Assert.Equal("Danger", frame.Tone);
        Assert.StartsWith("-4", frame.Right);
        frame.Air(BombRules.OxygenDelta(2, true));
        Assert.StartsWith("+16", frame.Right);
        frame.Air(BombRules.OxygenDelta(0, true));
        Assert.StartsWith("0 HP", frame.Right);
        Assert.Contains("暂停", frame.Left);
    }

    [Fact]
    public void Personal_warnings_prioritize_death_then_control_and_never_follow_spectators()
    {
        var frame = new RouletteFrame();
        frame.Hunt(false, .9);
        Assert.Contains("猎杀", frame.Alert(0));
        frame.Warn(WarningKind.Notice, "提示");
        frame.Traffic(1, 1, false);
        frame.Ledger(true, 2);
        Assert.Contains("死亡", frame.Alert(0));
        Assert.Equal("准备停止", frame.Alert(1));
        Assert.Empty(frame.Alert(2));
        frame.HidePersonal();
        Assert.Empty(frame.Alert(0));
        Assert.Empty(frame.Right);
        Assert.Empty(frame.Left);
        Assert.Contains("结算", frame.Phase);
        frame.Traffic(2, 1, false);
        Assert.Equal("停步停火", frame.Left);
        Assert.Equal("可安拆包", frame.Right);
        var saved = new RouletteFrame();
        saved.Ledger(false, 1);
        Assert.Empty(saved.Alert(0));
    }

    [Fact]
    public void Quiz_respects_binding_order_and_hides_expired_choices()
    {
        var quiz = new BombRules.Quiz();
        quiz.Ask(20, false, new Random(29));
        var keys = RandomSkillKeys.FromClient(["Z", "MOUSE5", "C"]);
        var frame = new RouletteFrame();
        frame.Quiz(quiz, keys, 17, 23);
        Assert.Equal(.5, frame.Meter);
        Assert.Contains($"[鼠标5] {quiz.Choices[1]}", frame.Right);
        quiz.Answer(17, 2, 23);
        frame.Quiz(quiz, keys, 17, 24);
        Assert.Equal("本题已作答", frame.Right);
        var expired = new RouletteFrame();
        expired.Quiz(quiz, keys, 17, 26);
        Assert.Empty(expired.Right);
    }

    [Fact]
    public void Pinned_cards_and_sparse_skill_bindings_keep_their_slots()
    {
        var layout = CombatHudLayout.Default;
        for (int i = 0; i < 7; i++) layout = layout.TogglePin("card_" + i);
        Assert.Equal(6, layout.Pins().Length);
        Assert.DoesNotContain("card_6", layout.Pins());
        Assert.Equal(layout, layout.TogglePin("bad,key"));
        layout = layout.TogglePin("card_0").TogglePin("card_6");
        var copy = System.Text.Json.JsonSerializer.Deserialize<CombatHudLayout>(
            System.Text.Json.JsonSerializer.Serialize(layout));
        Assert.Equal(layout, copy!.Clamp());
        var owned = Enumerable.Range(0, 8).Select(i => new RandomBuffView($"card_{i}", $"B-{i}",
            "卡", "B", "移动", "简", "详", 1, 2, 1)).ToArray();
        var active = owned[7] with { Active = true };
        owned[7] = active;
        var view = new RandomPlayerView(1, 1, 0, false, false, false, "", [], owned)
        {
            ActiveBindings = [new(3, active)], SkillKeys = new("X", "C", "V")
        };
        var values = new Dictionary<string, RandomHudReadout>
        {
            [active.Key] = new("1.8", RandomHudState.Cooldown, .4f, "0/2")
        };
        var hud = CombatHudContent.FromSnapshot(new(view, values, 60), RandomDescriptionMode.Detailed, layout.Pins());
        Assert.Equal(layout.Pins(), hud.Buffs.Take(6).Select(card => card.Key));
        var skill = Assert.Single(hud.Skills);
        Assert.Equal(3, skill.Slot);
        Assert.Contains("[V]", skill.Caption);
        Assert.Contains("0/2", skill.Caption);
        Assert.Equal(.4f, skill.Reading!.Progress);
        Assert.Equal(7, RandomMenuPresentation.Collection(view, 2).Length);
        Assert.Same(active, Assert.Single(RandomMenuPresentation.Collection(view, 1)));
        Assert.Empty(RandomMenuPresentation.Collection(view, 3));
    }

    [Fact]
    public void Shop_preview_uses_actual_paid_level_and_does_not_reroll_the_shop()
    {
        var match = new RandomMatch(shuffle: _ => { }, roll: () => 0);
        match.Start();
        match.ObservePlayer(new("a","A",2));
        match.BeginRound(1, ["a"]);
        var before = match.View("a", true)!;
        var offer = before.Offers.First(c => c.Quality == "B" && c.MaxLevel > 1);
        Assert.True(match.Purchase("a", offer.Key, before.Revision, true).Success);
        var after = match.View("a", true)!;
        Assert.Null(match.ShopInfo("a", offer.Key, before.Revision));
        var preview = match.ShopInfo("a", offer.Key, after.Revision)!;
        Assert.Equal(offer.Cost, preview.Invested);
        Assert.Equal(2, preview.NextLevel!.Level);
        Assert.All(preview.Upgrades, change =>
        {
            Assert.Equal(1, change.Cost);
            Assert.Contains("→", RandomMenuPresentation.BasePreview(change));
        });
        Assert.Equal(after.Owned.Select(c => c.Key), match.HudView("a")!.Owned.Select(c => c.Key));
        var same = match.View("a", true)!;
        Assert.Equal(after.Revision, same.Revision);
        Assert.Equal(after.Offers, same.Offers);
        match.EndRound(1);
        Assert.Null(match.HudView("a"));
    }

    [Fact]
    public void One_primary_cue_yields_to_danger_or_forced_exposure()
    {
        Assert.Equal("", RandomVisualRules.Primary(true, true, true, true, true, true));
        Assert.Equal("shield", RandomVisualRules.Primary(false, true, true, true, true, true));
        Assert.Equal("ram", RandomVisualRules.Primary(false, false, true, true, true, true));
        Assert.Equal("jet", RandomVisualRules.Primary(false, false, false, true, true, true));
        Assert.Equal("surge", RandomVisualRules.Primary(false, false, false, false, true, true));
        Assert.Equal("drain", RandomVisualRules.Primary(false, false, false, false, false, true));
        var shield = new ChargeShield(1);
        shield.Absorb(999, 5);
        Assert.Equal(5.4f, shield.FlashUntil);
        shield.Absorb(1, 6);
        Assert.Equal(5.4f, shield.FlashUntil);
    }

    [Fact]
    public void All_roulette_assets_are_in_the_shipping_path_and_combat_panels_pass_input_through()
    {
        var repo = new DirectoryInfo(AppContext.BaseDirectory);
        while (repo != null && !Directory.Exists(Path.Combine(repo.FullName,"cs","game-plugin"))) repo = repo.Parent;
        Assert.NotNull(repo);
        var root = Path.Combine(repo.FullName, "cs/game-plugin/Features/InGameMenu/resources/panorama");
        var manifest = File.ReadAllText(Path.Combine(repo.FullName, "scripts/build-caoren-menu-audio.ps1"));
        string Style(string name) => File.ReadAllText(Path.Combine(root, "styles/custom_game", name + ".vcss"));
        foreach (var name in new[] { "caoren_chaos_reveal", "caoren_chaos_hud", "caoren_roulette_icons", "caoren_carnival" })
            Assert.Contains("'" + name + "'", manifest);
        var combat = XDocument.Load(Path.Combine(root, "layout/custom_game/caoren_chaos_hud.vxml"));
        Assert.All(combat.Descendants().Where(x => x.Name.LocalName is "Panel" or "Label"),
            el => Assert.Equal("false", (string?)el.Attribute("hittest")));
        Assert.Empty(combat.Descendants("Button"));
        Assert.Null(combat.Root!.Element("Panel")!.Attribute("id"));
        var icons = Style("caoren_roulette_icons");
        var reveal = Style("caoren_chaos_reveal");
        void Asset(string id, bool motion)
        {
            var name = "roulette_" + id.ToLowerInvariant() + (motion ? "_motion" : "");
            Assert.Contains("/" + name + ".vsvg", motion ? reveal : icons);
            var svg = XDocument.Load(Path.Combine(root, "images/custom_game", name + ".svg"));
            Assert.Contains(svg.Descendants(), e => e.Name.LocalName == "path");
            if (motion) Assert.Equal("0 0 1792 1120", (string?)svg.Root!.Attribute("viewBox"));
        }
        foreach (var game in ChaosRules.Current.Games)
        {
            Assert.False(string.IsNullOrWhiteSpace(game.Hint));
            Asset(game.Id, false);
            Asset(game.Id, true);
        }
        foreach (var item in ChaosRules.Current.Modifiers)
        {
            Assert.False(string.IsNullOrWhiteSpace(item.Hint));
            Asset(item.Id, false);
        }
    }
}
