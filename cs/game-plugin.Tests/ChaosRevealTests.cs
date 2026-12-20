using CaorenCup.Gamemodes.Chaos;
using Xunit;

namespace CaorenCup.Tests;

public class ChaosRevealTests
{
    private static ChaosRule Rule(string id) => new() {
        Id=id, Name="修改"+id, Family=id, Category="生命", Enabled=true,
        HudTitle="临别礼花", Summary="阵亡时对贴身敌人造成伤害。", Description="造成 85 点伤害。" };

    private sealed class Surface(List<string> events, bool supported = true) : IRevealSurface
    {
        public RevealDraw Draw = null!;
        public readonly List<RevealCard[]> Loaded = [];
        public bool Prepared = true;
        public int Cues;
        public bool Prepare(RevealDraw draw) { Draw = draw; events.Add("prepare"); return supported; }
        public bool AdvancePreparation(float now) => Prepared;
        public void Show(bool compact) => events.Add(compact ? "compact" : "full");
        public void RefreshAudience(float now) { }
        public void LoadBatch(int batch) { Loaded.Add(Draw.Batch(batch).ToArray()); events.Add("load"); }
        public void Spin(bool fast) => events.Add(fast ? "fast" : "spin");
        public void PinBatch() => events.Add("pin");
        public void Hide() => events.Add("hide");
        public void Cue() => Cues++;
    }

    private static void Run(ChaosReveal reveal, float end, float interval = 0.0625f)
    {
        for (var tick = 0; tick * interval <= end; tick++)
        {
            var now = tick * interval;
            reveal.Tick(now);
            reveal.Tick(now);
        }
    }

    [Fact]
    public void A_spectator_still_reading_the_chaos_guide_does_not_receive_wheel_presentation()
    {
        Assert.True(ChaosRevealHud.HideFor(new(1, "chaos")));
        Assert.False(ChaosRevealHud.HideFor(null));
        Assert.False(ChaosRevealHud.HideFor(new(2, "random")));
    }

    [Theory]
    [InlineData(1, new[] { 1 })]
    [InlineData(2, new[] { 2 })]
    [InlineData(3, new[] { 2, 1 })]
    [InlineData(4, new[] { 2, 2 })]
    [InlineData(5, new[] { 2, 2, 1 })]
    [InlineData(11, new[] { 2, 2, 2, 2, 2, 1 })]
    public void Every_selected_card_rolls_once_in_order_and_chat_waits_for_last_stop(int count, int[] batches)
    {
        var events = new List<string>();
        var surface = new Surface(events);
        var group = Enumerable.Range(0, count).Select(i => new ChaosRule
        {
            Id = i.ToString(), Name = "修改", Family = i.ToString(), Category = RevealCard.Categories[i % 7],
            Enabled = true, Description = i.ToString(), HudTitle = "规则" + (char)('甲' + i)
        }).ToArray();
        var reveal = new ChaosReveal(surface, rules => { Assert.Equal(group, rules); events.Add("chat"); }, _ => {});
        reveal.Start(group, group, 0, 15, new(4));
        Run(reveal, 25);
        Assert.Equal(batches, surface.Loaded.Select(cards => cards.Length));
        Assert.Equal(group.Select(RevealCard.From), surface.Loaded.SelectMany(cards => cards));
        Assert.Equal(batches.Length, events.Count(e => e is "spin" or "fast"));
        Assert.Equal(batches.Length, events.Count(e => e == "pin"));
        Assert.Equal(20 * batches.Length, surface.Cues);
        Assert.Equal(new[] { "pin", "chat", "hide" }, events.Where(e => e != "compact").TakeLast(3));
        Assert.Single(events, e => e == "chat");
        Assert.False(reveal.Waiting);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Shopping_clock_starts_at_last_pin_or_native_fallback_not_round_start(bool supported)
    {
        var events = new List<string>();
        var shop = new RoundShop();
        shop.Begin(false, true, 0);
        float now = 120;
        var surface = new Surface(events, supported);
        var draw = new ChaosReveal(surface, _ => shop.Reveal(now), _ => { });
        var group = Enumerable.Range(1, 5).Select(i => Rule($"r{i}")).ToArray();
        draw.Start(group, group, now, 15, new Random(287));
        while (draw.Waiting && now < 145)
        {
            Assert.Equal(ShopStage.Draw, shop.Stage(now));
            now += .0625f;
            draw.Tick(now);
        }
        Assert.Equal(supported ? 3 : 0, events.Count(e => e == "pin"));
        Assert.Equal(ShopStage.Read, shop.Stage(now));
        Assert.Equal(ShopStage.Buy, shop.Stage(now + 5));
        Assert.Equal(15, shop.Remaining(now + 5));
        Assert.Equal(now + 20, shop.Deadline);
    }

    [Fact]
    public void Early_unfreeze_moves_the_current_spin_without_restarting_and_finishes_the_remaining_batch()
    {
        var events = new List<string>();
        var surface = new Surface(events);
        var group = new[] { Rule("A"), Rule("B"), Rule("C") };
        var reveal = new ChaosReveal(surface, _ => events.Add("chat"), _ => {});
        reveal.Start(group, group, 0, 15, new(4));
        reveal.Tick(0);
        reveal.Tick(.5f);
        reveal.Tick(1);
        reveal.EndFreeze();
        reveal.EndFreeze();
        Assert.Equal(new[] { "prepare", "load", "full", "spin", "compact" }, events);
        for (var now = 1.25f; now < 10; now += .25f) reveal.Tick(now);
        Assert.Equal(new[] { "pin", "load", "fast", "pin", "chat", "hide" }, events.Skip(5));
    }

    [Fact]
    public void Preparation_that_outlasts_freeze_still_starts_a_real_spin()
    {
        var events = new List<string>();
        var surface = new Surface(events) { Prepared = false };
        var group = new[] { Rule("A") };
        var reveal = new ChaosReveal(surface, _ => events.Add("chat"), _ => {});
        reveal.Start(group, group, 0, 1, new(4));
        reveal.Tick(1.5f);
        Assert.Equal(new[] { "prepare" }, events);
        surface.Prepared = true;
        reveal.Tick(2);
        reveal.Tick(2.5f);
        Assert.Equal(new[] { "prepare", "load", "compact", "fast" }, events);
    }

    [Fact]
    public void Missing_hud_or_round_end_flushes_details_once_but_cancel_leaks_no_previous_group()
    {
        var events = new List<string>();
        var a = new[] { Rule("A") };
        var b = new[] { Rule("B") };
        var reveal = new ChaosReveal(new Surface(events), g => events.Add("sent:" + g[0].Id), _ => {});
        reveal.Start(a,a,0,15,new(1));
        reveal.Cancel();
        reveal.Start(b,b,1,15,new(2));
        reveal.FinishWithoutHud();
        reveal.FinishWithoutHud();
        Assert.DoesNotContain("sent:A",events);
        Assert.Single(events,x=>x=="sent:B");

        var missing = new ChaosReveal(new Surface(events, false), _ => events.Add("missing"), _ => {});
        missing.Start(a,a,0,15,new(1));
        missing.Tick(20);
        Assert.Single(events,x=>x=="missing");
    }

    [Fact] public void Legacy_or_numeric_display_copy_never_falls_back_to_chat_parameters()
    {
        var r=new ChaosRule{Id="custom",Name="85点伤害",Family="custom",Summary="造成 85 点伤害",Description="半径 90，伤害 85。"};
        var card=RevealCard.From(r);
        Assert.Equal("规则修改",card.Title);
        Assert.Equal("本回合的玩法改变。",card.Summary);
        Assert.DoesNotContain("85",card.Summary);
    }
    [Fact] public void Overlay_uses_the_panel_attributes_of_the_working_game_menu()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "cs", "game-plugin")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var layouts = Path.Combine(dir.FullName, "cs/game-plugin/Features/InGameMenu/resources/panorama/layout/custom_game");
        var menu = System.Xml.Linq.XDocument.Load(Path.Combine(layouts, "caoren_admin_menu.vxml"));
        var reveal = System.Xml.Linq.XDocument.Load(Path.Combine(layouts, "caoren_chaos_reveal.vxml"));
        var slots = reveal.Descendants().Select(el => (string?)el.Attribute("id"))
            .Where(id => id?.StartsWith("slot") == true).ToArray();
        Assert.Equal(Enumerable.Range(0, 2).SelectMany(lane =>
            Enumerable.Range(0, RevealDraw.CardCount).Select(i => $"slot{lane}_{i}")), slots);
        var css = File.ReadAllText(Path.GetFullPath(Path.Combine(layouts, "../../styles/custom_game/caoren_chaos_reveal.vcss")));
        double LengthOf(string expression, string? source = null)
        {
            var match = System.Text.RegularExpressions.Regex.Match(source ?? css, expression);
            Assert.True(match.Success, expression);
            return double.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        }
        double tile = LengthOf(@"\.Tile \{ width: (\d+)px");
        double pitch = LengthOf(@"\.Lane1 \{ x: (\d+)px");
        double marker = LengthOf(@"\.Window \{ width: (\d+)px") / 2;
        Assert.Contains(".MarkerUpper, .MarkerLower { horizontal-align: center;", css);
        Assert.Contains(".Paired .Rail.Lower { visibility: visible; }", css);
        Assert.InRange(pitch - tile, 0, 10);
        Assert.Contains("animation-timing-function: linear;", css);
        Assert.Contains("animation-fill-mode: forwards;", css);
        Assert.Equal(2 * ChaosReveal.NormalSpin, LengthOf(@"\.Spinning \.Track \.Tile \{ animation-duration: ([\d.]+)s"));
        Assert.Equal(2 * ChaosReveal.FastSpin, LengthOf(@"\.Fast\.Spinning \.Track \.Tile \{ animation-duration: ([\d.]+)s"));
        var gaps = ChaosReveal.CueFractions.Zip(ChaosReveal.CueFractions.Skip(1), (a,b) => b - a).ToArray();
        Assert.All(gaps.Zip(gaps.Skip(1)), pair => Assert.True(pair.Second > pair.First));
        for (var i = 0; i < RevealDraw.CardCount; i++)
        {
            double lane = LengthOf(@"\.Lane" + i % 5 + @" \{ x: (\d+)px");
            Assert.InRange(lane, 0, 2 * marker - 1);
            var motion = System.Text.RegularExpressions.Regex.Match(css,
                "@keyframes 'ChaosSpin" + i / 5 + @"'\s*\{(?:[^{}]|\{[^{}]*\})*\}").Value;
            double begin = LengthOf(@"0% \{ transform: translateX\((-?\d+)px\)", motion);
            double end = LengthOf(@"50% \{ transform: translateX\((-?\d+)px\)", motion);
            var positions = System.Text.RegularExpressions.Regex.Matches(motion,
                @"([\d.]+)% \{ transform: translateX\((-?\d+)px\)")
                .Select(m => (Percent: double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture),
                    X: double.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture))).ToArray();
            var moving = positions.Where(point => point.Percent <= 50).ToArray();
            Assert.Equal(21, moving.Length);
            var distances = moving.Zip(moving.Skip(1), (a, b) => a.X - b.X).ToArray();
            Assert.All(distances, distance => Assert.True(distance > 0));
            Assert.All(distances.Zip(distances.Skip(1)), pair => Assert.True(pair.First > pair.Second));
            Assert.All(positions.Where(point => point.Percent >= 50), point => Assert.Equal(end, point.X));
            if (i == 0)
            {
                for (var cue = 0; cue < ChaosReveal.CueFractions.Count; cue++)
                {
                    double animationPercent = ChaosReveal.CueFractions[cue] * 50;
                    var next = Array.FindIndex(moving, point => point.Percent >= animationPercent);
                    Assert.InRange(next, 1, moving.Length - 1);
                    var (a, b) = (moving[next - 1], moving[next]);
                    double amount = (animationPercent - a.Percent) / (b.Percent - a.Percent);
                    double distance = begin - (a.X + (b.X - a.X) * amount);
                    Assert.InRange(distance - ((3 + cue) * pitch - marker), -.01, .01);
                }
            }
            Assert.Equal(i * pitch, lane + begin);
            Assert.Equal(ChaosReveal.CardsPassedPerSpin * pitch, begin - end);
            if (i == RevealDraw.Stop) Assert.InRange(marker - lane - end, 1, tile - 1);
        }
        var known = menu.Descendants().SelectMany(e => e.Attributes().Select(a => (e.Name, a.Name))).ToHashSet();
        foreach (var e in reveal.Descendants())
            foreach (var a in e.Attributes())
                Assert.Contains((e.Name, a.Name), known);
    }

    [Fact] public void Shipped_effects_have_intentional_qualitative_copy_and_keep_real_prerequisites()
    {
        var pool=ChaosPool.Read(Path.Combine(AppContext.BaseDirectory,"chaos-pool.json"));
        foreach(var r in pool.Rules) {
            var card=RevealCard.From(r);
            Assert.NotEqual("规则",card.Category);
            Assert.False(string.IsNullOrWhiteSpace(r.Summary));
            Assert.Equal(r.Summary,card.Summary);
            Assert.Equal(string.IsNullOrEmpty(r.HudTitle)?r.Name:r.HudTitle,card.Title);
            Assert.DoesNotMatch(@"[\d%×]",card.Title+card.Summary);
        }
        var explosion=pool.Rules.Single(r=>r.Id=="H15");
        Assert.Contains("85 点伤害",explosion.Description);
        Assert.Contains("bomb",pool.Rules.Single(r=>r.Id=="T04").Requires);
        Assert.DoesNotContain(pool.Rules.SelectMany(r=>r.Requires),x=>x.EndsWith("Verified")||x is "fall" or "headroom");
    }
}
