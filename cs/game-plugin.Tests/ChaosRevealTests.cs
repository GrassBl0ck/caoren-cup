using CaorenCup.Gamemodes.Chaos;
using Xunit;

namespace CaorenCup.Tests;

public class ChaosRevealTests
{
    private static ChaosRule Rule(string id) => new() {
        Id=id, Name="修改"+id, Family=id, Category="生命", Enabled=true,
        HudTitle="临别礼花", Summary="阵亡时对贴身敌人造成伤害。", Description="造成 85 点伤害。" };

    private sealed class Surface(List<string> events, bool ready = true) : IRevealSurface
    {
        public RevealDraw? Draw;
        public int Cues;
        public int CuesAtFirstStop;
        public bool Prepare(RevealDraw draw, bool compact) {
            Draw=draw; events.Add(compact ? "compact" : "strip"); return ready;
        }
        public bool Prepared = true;
        public bool AdvancePreparation(float now) => Prepared;
        public void Show(bool compact) { }
        public void RefreshAudience(float now) { }
        public void StartFirst() => events.Add("spin");
        public void PinFirst()
        {
            CuesAtFirstStop = Cues;
            events.Add("pin");
        }
        public void StartSecond() => events.Add("again");
        public void ShowResults() => events.Add("results");
        public void Hide() => events.Add("hide");
        public void Cue() => Cues++;
    }
    [Fact]
    public void A_spectator_still_reading_the_chaos_guide_does_not_receive_wheel_presentation()
    {
        Assert.True(ChaosRevealHud.HideFor(new(1, "chaos")));
        Assert.False(ChaosRevealHud.HideFor(null));
        Assert.False(ChaosRevealHud.HideFor(new(2, "random")));
    }

    [Fact] public void Both_cards_settle_before_detailed_chat_then_no_second_announcement()
    {
        var events = new List<string>();
        var surface = new Surface(events);
        var rules = new[]{Rule("A"), new ChaosRule { Id="B", Name="磁铁子弹", Family="B", Category="移动", Enabled=true, Summary="命中会把敌人拉向你。", Description="水平推力 −220。" }};
        ChaosReveal reveal = new(surface,g=>events.Add(g[0].Description),_=>{});
        reveal.Start(rules,rules,20,15,new(4));
        Assert.Equal(RevealCard.From(rules[0]),surface.Draw!.Strip[RevealDraw.FirstStop]);
        Assert.Equal(RevealCard.From(rules[1]),surface.Draw.Strip[RevealDraw.SecondStop]);
        reveal.Tick(20.3f);
        Assert.Equal(new[]{"strip"}, events);
        reveal.Tick(20.5f);
        reveal.Tick(24.8f);
        Assert.Equal(new[]{"strip","spin"}, events);
        reveal.Tick(24.9f);
        reveal.Tick(25.45f);
        reveal.Tick(28.8f);
        Assert.Equal(new[]{"strip","spin","pin","again"},events);
        reveal.Tick(28.95f);
        Assert.Equal(new[]{"strip","spin","pin","again","results"},events);
        reveal.Tick(29.2f); reveal.Tick(29.5f); reveal.EndFreeze(); reveal.Tick(40);
        Assert.Equal(new[]{"strip","spin","pin","again","results","造成 85 点伤害。","hide"}, events);
    }
    [Fact] public void A_late_tick_starts_the_first_spin_instead_of_skipping_it()
    {
        var events = new List<string>();
        var group = new[] { Rule("A"), Rule("B") };
        var reveal = new ChaosReveal(new Surface(events), _ => events.Add("details"), _ => { });
        reveal.Start(group, group, 0, 18, new(6));
        reveal.Tick(5.5f);
        reveal.Tick(6f);
        Assert.Equal(new[] { "strip", "spin" }, events);
        reveal.Tick(10.4f);
        Assert.Equal("pin", events[^1]);
        reveal.EndFreeze();
        Assert.Equal(new[] { "strip", "spin", "pin", "details", "hide" }, events);
    }

    [Theory]
    [InlineData(1, 0.015625f)]
    [InlineData(2, 0.015625f)]
    [InlineData(2, 0.20f)]
    public void Every_card_entering_the_pointer_gets_one_cue_per_spin(int cards, float tickInterval)
    {
        var events = new List<string>();
        var surface = new Surface(events);
        var group = Enumerable.Range(0, cards).Select(i => Rule(i.ToString())).ToArray();
        var reveal = new ChaosReveal(surface, _ => { }, _ => { });
        reveal.Start(group, group, 0, 15, new(4));
        for (var tick = 1; tick * tickInterval < 12; tick++)
        {
            var now = tick * tickInterval;
            reveal.Tick(now);
            reveal.Tick(now);
        }

        Assert.Equal(20 * cards, surface.Cues);
        if (cards == 2) Assert.Equal(20, surface.CuesAtFirstStop);
        Assert.Contains("results", events);
    }

    [Theory]
    [InlineData(1,1.1f)] [InlineData(8,15f)]
    public void Compact_view_shows_every_selection_without_spinning(int count,float seconds)
    {
        var events=new List<string>(); var surface=new Surface(events);
        var group=Enumerable.Range(0,count).Select(i=>Rule(i.ToString())).ToArray();
        var reveal=new ChaosReveal(surface,g=>events.Add("chat:"+g.Count),_=>{});
        reveal.Start(group,group,50,seconds,new(3)); reveal.Tick(50.25f); reveal.EndFreeze();
        Assert.Equal(count,surface.Draw!.Results.Length);
        Assert.Equal(0, surface.Cues);
        Assert.Equal(new[]{"compact","results","chat:"+count,"hide"},events);
    }
    [Fact] public void Cancel_drops_stale_result_and_early_unfreeze_flushes_only_the_current_one()
    {
        var events=new List<string>();var surface=new Surface(events);
        var reveal=new ChaosReveal(surface,g=>events.Add("sent:"+g[0].Id),_=>{});
        var a=new[]{Rule("A")};var b=new[]{Rule("B")};
        reveal.Start(a,a,0,10,new(1));reveal.Cancel();reveal.Tick(5);
        reveal.Start(b,b,12,8,new(2));reveal.EndFreeze();reveal.EndFreeze();
        Assert.DoesNotContain("sent:A",events);
        Assert.Single(events,x=>x=="sent:B");
    }
    [Theory] [InlineData(false,10)] [InlineData(true,0)]
    public void Missing_hud_or_no_freeze_still_delivers_details(bool ready,int freeze)
    {
        var events=new List<string>();var group=new[]{Rule("A")};
        var reveal=new ChaosReveal(new Surface(events,ready),g=>events.Add("detail"),_=>{});
        reveal.Start(group,group,0,freeze,new(1));reveal.Tick(100);
        Assert.False(reveal.Waiting); Assert.Single(events,x=>x=="detail");
    }
    [Fact] public void Freeze_ending_during_preparation_sends_details_once_without_opening_the_strip()
    {
        var events = new List<string>();
        var surface = new Surface(events) { Prepared = false };
        var reveal = new ChaosReveal(surface, _ => events.Add("chat"), _ => { });
        var group = new[] { Rule("A") };
        reveal.Start(group, group, 10, 6, new(1));
        reveal.Tick(10.5f);
        reveal.EndFreeze();
        surface.Prepared = true;
        reveal.Tick(20);
        Assert.Equal(new[] { "strip", "chat", "hide" }, events);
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
        Assert.Equal(Enumerable.Range(0, RevealDraw.CardCount).Select(i => "slot" + i), slots);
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
        Assert.Equal(2 * marker, LengthOf(@"\.Track \{ width: (\d+)px"));
        Assert.InRange(pitch - tile, 0, 10);
        // Horizontal endpoint tangents start and stop at rest; no intermediate key restarts the brake.
        Assert.Contains("animation-timing-function: cubic-bezier(0.10, 0, 0.035, 1);", css);
        Assert.Contains(".Tile.Run0, .Track.First .Tile { opacity: 1; }", css);
        const int bankSize = 5;
        double travel = (RevealDraw.CardCount - bankSize) * pitch;
        Assert.Equal(20 * pitch, travel);
        var cueDistances = ChaosReveal.CueFractions.Select(time =>
        {
            double left = 0, right = 1;
            for (var iteration = 0; iteration < 24; iteration++)
            {
                double t = (left + right) / 2;
                double u = 1 - t;
                double x = .30 * u * u * t + .105 * u * t * t + t * t * t;
                if (x < time) left = t;
                else right = t;
            }
            double parameter = (left + right) / 2;
            return travel * parameter * parameter * (3 - 2 * parameter);
        }).ToArray();
        Assert.Equal(20, cueDistances.Length);
        for (var i = 0; i < cueDistances.Length; i++)
            Assert.InRange(Math.Abs(cueDistances[i] - (pitch * (i + 3) - marker)), 0, 0.02);
        foreach (var (phase, stop, seconds) in new[] {
            ("First", RevealDraw.FirstStop, ChaosReveal.FirstSpin), ("Second", RevealDraw.SecondStop, ChaosReveal.SecondSpin) })
        {
            Assert.Equal((double)seconds * 2, LengthOf(@"\.Track\." + phase + @" \.Tile \{ animation-duration: ([\d.]+)s"), 3);
            for (var i = 0; i < slots.Length; i++)
            {
                var cell = reveal.Descendants().Single(el => (string?)el.Attribute("id") == slots[i]);
                Assert.Equal($"Tile Lane{i % 5} Run{i / 5}", (string?)cell.Attribute("class"));
                double lane = LengthOf(@"\.Lane" + i % 5 + @" \{ x: (\d+)px");
                Assert.InRange(lane, 0, 2 * marker - 1);
                var name = $"Chaos{phase}{i / 5}";
                Assert.Contains($".Track.{phase} .Run{i / 5} {{ animation-name: {name}; }}", css);
                var motion = System.Text.RegularExpressions.Regex.Match(css,
                    "@keyframes '" + name + @"'\s*\{(?:[^{}]|\{[^{}]*\})*\}").Value;
                // Keep the fallback paint bounds in the window for every bank.
                Assert.Equal(0d, LengthOf(@"100% \{ transform: translateX\((-?\d+)px\)", motion));
                double begin = lane + LengthOf(@"\s0% \{ transform: translateX\((-?\d+)px\)", motion);
                double slot = phase == "First" ? i : (i + bankSize) % slots.Length;
                Assert.Equal(slot * pitch, begin);
                if (phase == "Second")
                {
                    double previous = i * pitch - travel;
                    Assert.True(previous == begin || (previous + tile <= 0 && begin >= 2 * marker),
                        "Only offscreen cards may wrap between draws.");
                }
                var stops = System.Text.RegularExpressions.Regex.Matches(motion, @"([\d.]+)%\s*\{")
                    .Select(match => match.Groups[1].Value).ToArray();
                Assert.Equal(new[] { "0", "50", "99", "100" }, stops);
                double end = lane + LengthOf(@"50% \{ transform: translateX\((-?\d+)px\)", motion);
                Assert.Equal(begin - travel, end);
                Assert.Equal(end, lane + LengthOf(@"99% \{ transform: translateX\((-?\d+)px\)", motion));
                if (i == stop) Assert.InRange(marker - end, 1, tile - 1);
            }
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
