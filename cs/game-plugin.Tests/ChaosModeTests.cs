using CaorenCup.Gamemodes.Chaos;
using Xunit;

namespace CaorenCup.Tests;

public class ChaosModeTests
{
    [Fact]
    public void Missing_scheduled_companion_is_replaced_without_losing_the_primary_or_spending_too_few_points()
    {
        var main = Rule("G13", "primary", ["G08"], impact: 5);
        var companion = Rule("T07", "esp", impact: 2);
        var pool = new ChaosPool { Rules = [main, companion, Rule("G08","fire",impact:2),
            Rule("M07","fall"), Rule("T06","steps")] };
        string[] opening = ["G13","T07"];
        var previous = new HashSet<string>();
        Assert.Equal(opening, pool.Draw(7, previous, _ => true, new(3), preferred:opening)!.Select(r => r.Id));
        var replaced = pool.Draw(7, previous, r => r != companion, new(4), preferred:opening)!;
        Assert.Equal("G13", replaced[0].Id);
        Assert.Equal(7, replaced.Sum(r => r.Impact));
        Assert.DoesNotContain(replaced, r => r.Id is "G08" or "T07");
        Assert.Null(pool.Draw(7, previous, r => r != companion, new(5), countRange:new(2,2), preferred:opening));
    }

    [Fact]
    public void Classic_override_preserves_manual_targets_and_handles_disconnects()
    {
        var rules = new CaorenCup.Features.ClassicPresetRules();
        var before = CaorenCup.Features.ClassicPresetRules.Find("headshot")!;
        var decoy = CaorenCup.Features.ClassicPresetRules.Find("decoy")!;
        rules.Set(before, new(2), 1);
        rules.Set(before, new(0, 77), 2);
        var restore = rules.Override(decoy, 3);
        Assert.Equal(decoy, rules.For(2, 88)!.Rule);
        Assert.Equal(decoy, rules.For(3, 77)!.Rule);
        rules.Disconnect(77);
        restore();
        Assert.Equal(before, rules.For(2, 88)!.Rule);
        Assert.Null(rules.For(3, 77));
    }

    [Fact]
    public void Shield_window_uses_health_loss_per_life_and_resets_at_one_second_or_round_change()
    {
        var pool = ChaosPool.Read(Path.Combine(AppContext.BaseDirectory, "chaos-pool.json"));
        var shield = Assert.Single(pool.Rules.Single(r => r.Id == "H10").Effects);
        Assert.Equal("damage", shield.Kind);
        Assert.Equal(1, shield.Values["scale"]);
        int cap = (int)shield.Values["cap"];
        float seconds = (float)shield.Values["window"];
        // The schema exposes a base controller handle; a CLR downcast does not create the CS2 wrapper.
        var controller = typeof(CounterStrikeSharp.API.Core.CCSPlayerPawn).GetProperty("Controller");
        Assert.Equal("CBasePlayerController", controller!.PropertyType.GetGenericArguments().Single().Name);
        var window = new CaorenCup.Features.DamageLossWindow();
        Assert.Equal(65, window.Remaining(10, 0, cap, seconds));
        window.Record(10, 0, 45);
        Assert.Equal(20, window.Remaining(10, .5f, cap, seconds));
        window.Record(10, .5f, 20);
        Assert.Equal(0, window.Remaining(10, .9f, cap, seconds));
        Assert.Equal(65, window.Remaining(11, .9f, cap, seconds));
        Assert.Equal(45, window.Remaining(10, 1, cap, seconds));
        window.Clear();
        Assert.Equal(65, window.Remaining(10, 1.1f, cap, seconds));
    }

    private static ChaosRule Rule(string id,string family,string[]? conflicts=null,string[]? tags=null, int impact=1, string? variantGroup=null, bool enabled=true)
        => new(){Id=id,Name=id,Family=family,Enabled=enabled,VariantGroup=variantGroup,Impact=impact,Description=id,Conflicts=conflicts??[],Tags=tags??[]};
    [Fact] public void Periods_hold_through_duplicate_events_and_reset_on_match_restart()
    {
        var clock=new ChaosRotation();
        Assert.True(clock.NewRound(1,3,out var replace)); Assert.True(replace);
        Assert.False(clock.NewRound(1,3,out _));
        Assert.True(clock.NewRound(2,3,out replace)); Assert.False(replace);
        Assert.True(clock.NewRound(3,3,out replace)); Assert.False(replace);
        Assert.True(clock.NewRound(4,3,out replace)); Assert.True(replace);
        Assert.True(clock.NewRound(2,3,out replace)); Assert.True(replace);
        clock.Reset(); Assert.True(clock.NewRound(1,1,out replace)); Assert.True(replace);
    }
    [Fact] public void Handles_removed_rules_and_one_sided_conflicts_without_partial_groups()
    {
        var pool=new ChaosPool{ Rules=[Rule("a","1",["b","removed"]),Rule("b","2"),Rule("c","3")]};
        var empty=new HashSet<string>();
        for(int seed=0;seed<100;seed++){
            var drawn=pool.Draw(2,empty,_=>true,new(seed))!;
            Assert.Equal(2,drawn.Count); Assert.Contains(drawn,r=>r.Id=="c");
            Assert.Null(pool.Draw(3,empty,_=>true,new(seed)));
            Assert.Null(pool.Draw(2,new HashSet<string>{"c"},_=>true,new(seed)));
        }
    }
    [Fact] public void Ungrouped_rules_and_feasible_tiers_keep_their_uniform_odds()
    {
        var rules=Enumerable.Range(0,12).Select(i=>Rule("small"+i,"S"+i))
            .Append(Rule("double","D",impact:2)).ToArray();
        var pool=new ChaosPool{Rules=rules};
        var rng=new Random(9347);
        var hits=new Dictionary<string,int>();
        for(int i=0;i<12000;i++) {
            var group=pool.Draw(2,new HashSet<string>(),_=>true,rng)!;
            string first=group[0].Id;
            hits[first]=hits.GetValueOrDefault(first)+1;
            Assert.Equal(2,group.Sum(r=>r.Impact));
        }
        Assert.InRange(hits["double"],5750,6250);
        foreach(var r in rules.Take(12)) Assert.InRange(hits[r.Id],400,600);
    }
    [Theory]
    [InlineData(1,1)] [InlineData(2,1.5)] [InlineData(3,2)]
    [InlineData(4,2.25)] [InlineData(5,2.5)] [InlineData(6,2.5)] [InlineData(12,2.5)]
    public void Variants_share_the_total_ticket_schedule(int count, double total) =>
        Assert.Equal(total, count * ChaosPool.TicketsPerVariant(count), 12);

    [Fact] public void Variant_tickets_survive_filtering_without_changing_the_tier_lottery()
    {
        var pool=new ChaosPool{Rules=[
            Rule("short","v",variantGroup:"range"), Rule("expensive","v",impact:5,variantGroup:"range"),
            Rule("previous","v",variantGroup:"range"), Rule("unsupported","v",variantGroup:"range"),
            Rule("long","v",impact:4,variantGroup:"range"), Rule("off","v",variantGroup:"range",enabled:false),
            Rule("ordinary","ordinary"), Rule("two","other",impact:2),
            new ChaosRule{Id="dead",Name="dead",Family="dead",Description="",Enabled=true,Requires=["unavailable"]}
        ]};
        var previous=new HashSet<string>{"previous"};
        var environment=new HashSet<string>();
        var rng=new Random(815);
        var hits=new Dictionary<string,int>();
        for(int i=0;i<30000;i++) {
            var draw=pool.Draw(2,previous,r=>r.Id!="unsupported",rng,environment)!;
            string first=draw[0].Id;
            hits[first]=hits.GetValueOrDefault(first)+1;
            Assert.Equal(2,draw.Sum(r=>r.Impact));
        }
        Assert.Equal(3,hits.Count);
        // Equal tier odds. Within tier 1: 0.5 ticket vs 1 ticket; no ticket moves from dead ends.
        Assert.InRange(hits["two"],14600,15400);
        Assert.InRange(hits["short"],4770,5230);
        Assert.InRange(hits["ordinary"],9640,10360);
    }

    [Fact] public void Aimed_and_constant_glow_use_different_ticket_groups_in_the_installed_pool()
    {
        var pool=ChaosPool.Read(Path.Combine(AppContext.BaseDirectory,"chaos-pool.json"));
        var steady=pool.Rules.Single(r=>r.Id=="T10"); // 450 range, three impact
        var aimed=pool.Rules.Single(r=>r.Id=="T01");   // 650 range, three impact
        Assert.Equal(aimed.Family,steady.Family);
        Assert.Null(aimed.VariantGroup);
        Assert.NotNull(steady.VariantGroup);
        Assert.Equal(5,pool.Rules.Count(r=>r.Enabled && r.VariantGroup==steady.VariantGroup));
        var rng=new Random(9033);
        var previous=new HashSet<string>();
        int steadyHits=0;
        for(int i=0;i<12000;i++)
            if (Assert.Single(pool.Draw(3,previous,r=>r==steady||r==aimed,rng)!)==steady) steadyHits++;
        Console.WriteLine($"12000 draws: constant={steadyHits}, aimed={12000-steadyHits}");
        Assert.InRange(steadyHits,3800,4200);
    }

    [Fact] public void No_partial_draws_or_unfillable_tiers_or_same_family()
    {
        var empty=new HashSet<string>();
        var pool=new ChaosPool{Rules=[Rule("one","A"),Rule("alt","A"),Rule("two","B",impact:2)]};
        for(int i=0;i<32;i++) Assert.Equal("two",Assert.Single(pool.Draw(2,empty,_=>true,new(i))!).Id);
        Assert.Null(pool.Draw(int.MaxValue,empty,_=>true,new(0)));
        Assert.Null(pool.Draw(0,empty,_=>true,new(0)));
        Assert.Null(pool.Draw(2,new HashSet<string>{"two"},_=>true,new(0)));
    }
    [Fact] public void Startup_checks_for_a_disjoint_pair_not_just_one_lucky_first_group()
    {
        // Only AB, AC and BD work. AB has no partner; AC and BD are a viable rotation.
        var pool=new ChaosPool{Rules=[Rule("a","a",["d"]),Rule("b","b",["c"]),
            Rule("c","c",["d"]),Rule("d","d")]};
        for(int seed=0;seed<50;seed++){
            var first=pool.Draw(2,new HashSet<string>(),_=>true,new(seed),requireFollowingGroup:true);
            Assert.NotNull(first);
            Assert.NotNull(pool.Draw(2,first.Select(r=>r.Id).ToHashSet(),_=>true,new(seed)));
        }
    }
    [Theory]
    [InlineData("2-5", 2, 5)]
    [InlineData("3-3", 3, 3)]
    public void Quantity_uses_inclusive_bounds(string input, int min, int max)
    {
        Assert.True(ChaosCountRange.TryParse(input, out var range));
        Assert.Equal(new ChaosCountRange(min, max), range);
    }

    [Theory]
    [InlineData("0-5")]
    [InlineData("5-2")]
    [InlineData("2-5-7")]
    [InlineData("2")]
    [InlineData("2-999999999999")]
    public void Invalid_quantity_is_rejected(string input) =>
        Assert.False(ChaosCountRange.TryParse(input, out _));

    [Fact]
    public void Quantity_filters_real_draws_without_relaxing_budget_supplies_or_previous_group()
    {
        var pool = ChaosPool.Read(Path.Combine(AppContext.BaseDirectory, "chaos-pool.json"));
        var previous = new HashSet<string>();
        for (var i = 0; i < 30; i++)
        {
            var group = pool.Draw(7, previous, r => r.Requires.Length == 0 && r.Id != "H10",
                new(i), countRange: new(2,5));
            Assert.NotNull(group);
            Assert.InRange(group.Count, 2,5);
            Assert.Equal(7, group.Sum(r => r.Impact));
            Assert.DoesNotContain(group, r => previous.Contains(r.Id) || r.Requires.Length != 0 || r.Id == "H10");
            previous = group.Select(r => r.Id).ToHashSet();
        }
        Assert.Null(pool.Draw(7, previous, _ => true, new(0), countRange: new(8,10)));
        Assert.Null(pool.Draw(7, previous, _ => true, new(0), countRange: new(1,1)));
    }

    [Fact]
    public void Zeus_uses_the_replicated_engine_cvar_and_restores_only_its_own_value()
    {
        var pool = ChaosPool.Read(Path.Combine(AppContext.BaseDirectory, "chaos-pool.json"));
        var effect = Assert.Single(pool.Rules.Single(r => r.Id == "W08").Effects);
        Assert.Equal("cvar", effect.Kind);
        Assert.Equal(5, effect.Values["mp_taser_recharge_time"]);
        float current = 5;
        NumericCvar.RestoreIfOwned(() => current, value => current = value, 5, 19.5f);
        Assert.Equal(19.5f, current);
        current = 12;
        NumericCvar.RestoreIfOwned(() => current, value => current = value, 5, 19.5f);
        Assert.Equal(12, current);
    }

    [Fact] public void Installed_catalog_has_two_legal_disjoint_groups_and_respects_caps()
    {
        var pool=ChaosPool.Read(Path.Combine(AppContext.BaseDirectory,"chaos-pool.json"));
        var prev=new HashSet<string>();
        for (int seed=0;seed<400;seed++) {
            var drawn=pool.Draw(1+seed%16,prev,r=>r.Requires.Length==0,new(seed))!;
            Assert.NotNull(drawn); Assert.Equal(1+seed%16,drawn.Sum(r=>r.Impact)); Assert.Equal(drawn.Count,drawn.Select(r=>r.Family).Distinct().Count());
            Assert.All(drawn,r=>{Assert.DoesNotContain(r.Id,prev);Assert.True(r.Enabled);Assert.True(r.Effects.Length+r.Cycle.Length>0);});
            foreach(var cap in pool.Limits) Assert.True(drawn.Count(r=>r.Tags.Contains(cap.Key))<=cap.Value);
            foreach(var r in drawn) Assert.DoesNotContain(drawn,other=>r.Conflicts.Contains(other.Id));
            prev=drawn.Select(r=>r.Id).ToHashSet();
        }
    }
    [Theory]
    [InlineData(7)] [InlineData(10)] [InlineData(25)] [InlineData(40)] [InlineData(60)] [InlineData(80)]
    public void Real_pool_can_validate_large_exact_disjoint_groups(int budget)
    {
        var pool=ChaosPool.Read(Path.Combine(AppContext.BaseDirectory,"chaos-pool.json"));
        var environment=pool.Rules.SelectMany(r=>r.Requires).ToHashSet();
        for(int seed=0;seed<8;seed++)
        {
            var group=pool.Draw(budget,new HashSet<string>(),r=>r.Id!="M10",new(seed),environment,true);
            Assert.NotNull(group);
            Assert.Equal(budget,group.Sum(r=>r.Impact));
            Assert.Equal(group.Count,group.Select(r=>r.Family).Distinct().Count());
            Assert.All(group,r=>Assert.DoesNotContain(group,other=>r.Conflicts.Contains(other.Id)));
        }
    }
    [Fact] public void Attainable_sums_match_exhaustive_subsets_including_supply_and_tag_limits()
    {
        var rules = new[] {
            Rule("a","first",tags:["cap"],impact:4), Rule("b","first",impact:5),
            new ChaosRule{Id="c",Name="c",Family="c",Enabled=true,Impact=3,Description="",Requires=["item"]},
            new ChaosRule{Id="d",Name="d",Family="d",Enabled=true,Impact=1,Description="",Supplies=["item"],Tags=["cap"]},
            Rule("e","e",["f"],impact:2), Rule("f","f",tags:["cap"],impact:4)
        };
        bool Compatible(ChaosRule x,ChaosRule y) => x.Family!=y.Family &&
            !x.Conflicts.Contains(y.Id) && !y.Conflicts.Contains(x.Id);
        var solver=new BudgetCompletion(rules,new(){["cap"]=1},new HashSet<string>(),Compatible);
        foreach (var fixedRule in rules) {
            var available=rules.Where(r=>Compatible(r,fixedRule)
                && !(r.Tags.Contains("cap") && fixedRule.Tags.Contains("cap"))).ToArray();
            var sums=new HashSet<int>();
            for(int mask=0;mask<(1<<available.Length);mask++){
                var set=available.Where((r,i)=>(mask & (1<<i))!=0).Append(fixedRule).ToArray();
                if(set.Count(r=>r.Tags.Contains("cap"))>1 ||
                    set.Any(r=>set.Any(t=>r!=t&&!Compatible(r,t))) ||
                    set.Any(r=>r.Requires.Any(k=>!set.Any(t=>t.Supplies.Contains(k))))) continue;
                sums.Add(set.Sum(r=>r.Impact)-fixedRule.Impact);
            }
            for(int target=0;target<=20;target++) Assert.Equal(sums.Contains(target),
                solver.CanReach(target,available,[fixedRule],new(){["cap"]=fixedRule.Tags.Length}));
        }
    }
    [Fact] public void Scored_end_is_consumed_once_even_when_engine_counts_late_or_not_at_all()
    {
        var c=new CompletedRounds();
        Assert.Equal(1,c.Start(1)); c.Scored(); c.Scored();
        Assert.Equal(2,c.Start(1)); Assert.Equal(2,c.Start(2));
        Assert.Equal(2,c.Start(2)); c.Scored(); Assert.Equal(3,c.Start(2));
        Assert.Equal(1,c.Start(1)); c.Reset(); Assert.Equal(1,c.Start(1));
    }
    [Fact] public void Late_dependency_from_another_selected_rule_is_valid()
    {
        var smoke=new ChaosRule{Id="smoke",Name="smoke",Family="smoke",Description="",Enabled=true,Requires=["smoke-grenade"]};
        var kit=new ChaosRule{Id="kit",Name="kit",Family="kit",Description="",Enabled=true,Supplies=["smoke-grenade"]};
        var pool=new ChaosPool{Rules=[smoke,kit]};var env=new HashSet<string>();
        Assert.Null(pool.Draw(1,new HashSet<string>{"kit"},_=>true,new(7),env));
        Assert.Equal(2,pool.Draw(2,new HashSet<string>(),_=>true,new(7),env)!.Count);
    }
    [Fact] public void Adding_a_variant_with_shared_setting_is_filtered_without_a_manual_conflict_pair()
    {
        ChaosRule Row(string id)=>new(){Id=id,Name=id,Family=id,Enabled=true,Description="",
            Effects=[new(){Kind="cvar",Values=new(){["sv_gravity"]=700}}]};
        Assert.Null(new ChaosPool{Rules=[Row("custom-a"),Row("custom-b")]}.Draw(2,new HashSet<string>(),_=>true,new(0)));
    }
    [Fact] public void Rejects_unknown_fields_and_out_of_range_modifiers()
    {
        Assert.Throws<InvalidDataException>(()=>ChaosParameters.Validate(new(){Kind="cvar",Values=new(){["does_not_exist"]=1}}));
        Assert.Throws<InvalidDataException>(()=>ChaosParameters.Validate(new(){Kind="jump",Values=new(){["push"]=9000}}));
    }
}
