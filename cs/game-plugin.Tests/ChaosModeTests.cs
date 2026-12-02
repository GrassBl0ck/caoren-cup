using CaorenCup.Gamemodes.Chaos;
using Xunit;

namespace CaorenCup.Tests;

public class ChaosModeTests
{
    private static ChaosRule Rule(string id,string family,string[]? conflicts=null,string[]? tags=null)
        => new(){Id=id,Name=id,Family=family,Enabled=true,Description=id,Conflicts=conflicts??[],Tags=tags??[]};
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
    [Fact] public void Rules_can_be_added_without_code_and_family_size_does_not_inflate_probability()
    {
        var pool=new ChaosPool{Rules=Enumerable.Range(0,15).Select(i=>Rule(i.ToString(),"A")).Append(Rule("new","B")).ToArray()};
        var rng=new Random(294); int b=0;
        for(int i=0;i<2000;i++) if(pool.Draw(1,new HashSet<string>(),_=>true,rng)![0].Family=="B")b++;
        Assert.InRange(b,900,1100);
        Assert.Equal(2,pool.Draw(2,new HashSet<string>(),_=>true,rng)!.Select(r=>r.Family).Distinct().Count());
    }
    [Fact] public void Installed_catalog_has_two_legal_disjoint_groups_and_respects_caps()
    {
        var pool=ChaosPool.Read(Path.Combine(AppContext.BaseDirectory,"chaos-pool.json"));
        var prev=new HashSet<string>();
        for (int seed=0;seed<400;seed++) {
            var drawn=pool.Draw(2+seed%5,prev,r=>r.Requires.Length==0,new(seed))!;
            Assert.NotNull(drawn); Assert.Equal(2+seed%5,drawn.Count);
            Assert.All(drawn,r=>{Assert.DoesNotContain(r.Id,prev);Assert.True(r.Enabled);Assert.True(r.Effects.Length+r.Cycle.Length>0);});
            foreach(var cap in pool.Limits) Assert.True(drawn.Count(r=>r.Tags.Contains(cap.Key))<=cap.Value);
            foreach(var r in drawn) Assert.DoesNotContain(drawn,other=>r.Conflicts.Contains(other.Id));
            prev=drawn.Select(r=>r.Id).ToHashSet();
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
