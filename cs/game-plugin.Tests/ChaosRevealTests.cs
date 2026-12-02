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
        public bool Prepare(RevealDraw draw, bool compact) {
            Draw=draw; events.Add(compact ? "compact" : "strip"); return ready;
        }
        public bool Prepared = true;
        public bool AdvancePreparation(float now) => Prepared;
        public void Show(bool compact) { }
        public void StartFirst() => events.Add("spin");
        public void PinFirst() => events.Add("pin");
        public void StartSecond() => events.Add("again");
        public void ShowResults() => events.Add("results");
        public void Hide() => events.Add("hide");
        public void Cue() { }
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
        foreach (float t in new[]{.2f,2.5f,3f,4f}) reveal.Tick(20+t);
        Assert.Equal(new[]{"strip","spin","pin","again","results"},events);
        reveal.Tick(24.25f); reveal.Tick(24.5f); reveal.EndFreeze(); reveal.Tick(40);
        Assert.Equal(new[]{"strip","spin","pin","again","results","造成 85 点伤害。","hide"}, events);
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
