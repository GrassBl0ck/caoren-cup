using CaorenCup.Contracts;
using CaorenCup.Gamemodes.Random;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class RandomModeTests
{
    private static RandomMatch ActiveDraft()
    {
        var cards = Enumerable.Range(1, 5).Select(i =>
            new BuffDefinition($"active{i}", $"D-{i}", $"主动 {i}", "战术", "简", "详", 1, Cost: 1) { Active = true });
        var match = new RandomMatch(cards.ToArray(), shuffle: _ => { }, roundCoupons: 2);
        match.Start();
        return match;
    }

    private static RandomPlayerView FillActiveSlots(RandomMatch match)
    {
        for (var i = 1; i <= 3; i++)
        {
            Assert.True(match.BeginRound(i, ["p"]));
            Buy(match, $"active{i}");
            Assert.True(match.EndRound(i));
        }
        Assert.True(match.BeginRound(4, ["p"]));
        var view = match.View("p", true)!;
        Assert.Equal(new[] { "active1", "active2", "active3" }, view.ActiveBindings.Select(binding => binding.Card.Key));
        Assert.Equal(new[] { 1, 2, 3 }, view.ActiveBindings.Select(binding => binding.Slot));
        return view;
    }

    [Fact]
    public void Fourth_active_card_only_charges_after_a_confirmed_in_place_exchange()
    {
        var match = ActiveDraft();
        var before = FillActiveSlots(match);
        var result = match.Purchase("p", "active4", before.Revision, true);
        Assert.True(result.Pending);
        Assert.False(result.Success);
        var pending = match.View("p", true)!;
        Assert.Equal(before.Coupons, pending.Coupons);
        Assert.Equal("active4", pending.PendingActiveCard?.Key);
        Assert.Equal(before.ActiveBindings, pending.ActiveBindings);
        Assert.False(match.AllDraftsComplete(["p"]));
        Assert.False(match.Purchase("p", "active5", pending.Revision, true).Success);
        Assert.False(match.ResolveActiveChoice("p", "active2", before.Revision, true).Success);
        Assert.True(match.ResolveActiveChoice("p", "active2", pending.Revision, true).Success);
        var after = match.View("p", true)!;
        Assert.Equal(before.Coupons, after.Coupons); // One coupon paid, one refunded for the old skill.
        Assert.Null(after.PendingActiveCard);
        Assert.Equal(new[] { "active1", "active4", "active3" }, after.ActiveBindings.Select(binding => binding.Card.Key));
        Assert.Equal(0, match.Level("p", "active2"));
        Assert.False(match.AllDraftsComplete(["p"]));
        Assert.Equal(1, after.PurchasesRemaining);
        Assert.True(match.Purchase("p", "active5", after.Revision, true).Pending);
        Assert.True(match.ResolveActiveChoice("p", "active1", match.View("p", true)!.Revision, true).Success);
        Assert.True(match.AllDraftsComplete(["p"]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Declining_the_new_card_or_letting_freeze_expire_preserves_all_three_slots_and_coupons(bool timeout)
    {
        var match = ActiveDraft();
        var before = FillActiveSlots(match);
        Assert.True(match.Purchase("p", "active4", before.Revision, true).Pending);
        var pending = match.View("p", true)!;
        if (timeout)
        {
            Assert.False(match.ResolveActiveChoice("p", "active1", pending.Revision, false).Success);
            match.CancelActiveChoices();
        }
        else Assert.True(match.ResolveActiveChoice("p", "active4", pending.Revision, true).Success);
        var after = match.View("p", true)!;
        Assert.Null(after.PendingActiveCard);
        Assert.Equal(before.Coupons, after.Coupons);
        Assert.Equal(before.ActiveBindings, after.ActiveBindings);
        Assert.False(match.AllDraftsComplete(["p"]));
    }

    [Fact]
    public void All_present_players_must_purchase_or_explicitly_skip_in_the_current_round()
    {
        var match = ActiveDraft();
        Assert.True(match.BeginRound(1, ["p", "q", "bot"]));
        Buy(match, "active1");
        var q = match.View("q", true)!;
        Assert.False(match.AllDraftsComplete([]));
        Assert.False(match.AllDraftsComplete(["p", "q"]));
        Assert.True(match.SkipDraft("q", q.Revision, true).Success);
        Assert.False(match.Purchase("q", "active1", match.View("q", true)!.Revision, true).Success);
        Assert.False(match.AllDraftsComplete(["p", "q"]));
        Assert.True(match.SkipDraft("p", match.View("p", true)!.Revision, true).Success);
        Assert.True(match.AllDraftsComplete(["p", "q"]));
        Assert.False(match.AllDraftsComplete(["p", "q", "bot"]));
        Assert.True(match.EndRound(1));
        Assert.True(match.BeginRound(2, ["p", "q"]));
        Assert.False(match.AllDraftsComplete(["p", "q"]));
    }

    [Theory]
    [InlineData(1, 10f, 100f, null)]
    [InlineData(1, 10f, 30f, null)]
    [InlineData(2, 10f, 30f, 20f)]
    [InlineData(2, 10f, 20.01f, 20f)]
    [InlineData(3, 10f, 20f, null)]
    [InlineData(3, 10f, 19f, null)]
    [InlineData(3, 10f, 14f, null)]
    public void Ready_draft_deadline_preserves_the_first_round_and_only_shortens_to_ten_seconds(
        int round, float now, float originalDeadline, float? expected)
    {
        Assert.Equal(expected, RandomMatch.EarlierReadyFreezeDeadline(round, now, originalDeadline));
    }

    private static RandomMatch Match()
    {
        // Exercise the original reload and first-aid handlers with an explicit legacy pool.
        BuffDefinition[] cards = [
            new(RandomCatalog.Reload, "D-1", "换弹售后", "防御", "回复", "换弹回复", 3),
            new(RandomCatalog.Medkit, "D-2", "口袋急救包", "防御", "急救", "残血急救", 3),
            new(RandomCatalog.Ghost, "D-3", "幽灵快递", "控场", "遗产", "阵亡投掷", 1)
        ];
        var match = new RandomMatch(cards, roundCoupons: 1);
        match.Start();
        match.BeginRound(1, ["p"]);
        return match;
    }
    private static void Buy(RandomMatch m, string key) => Assert.True(m.Purchase("p", key, m.View("p", true)!.Revision, true).Success);
    [Fact] public void Duplicate_round_and_reconnect_do_not_mint_coupons_and_half_keeps_upgrades()
    {
        var m = Match(); Buy(m, RandomCatalog.Reload);
        Assert.False(m.BeginRound(1, ["p"])); Assert.Equal(0, m.View("p", true)!.Coupons);
        Assert.True(m.EndRound(1)); Assert.False(m.EndRound(1));
        for (var n = 2; n <= 13; n++) { Assert.True(m.BeginRound(n, ["p"])); if(n < 13) m.EndRound(n); }
        var v = m.View("p", true)!; Assert.Equal(12, v.Coupons); Assert.Single(v.Owned); Assert.Equal(1, v.Owned[0].Level);
        Assert.Equal(0, m.View("late", true)!.Coupons);
        for (var n = 14; n <= 24; n++) { m.EndRound(n-1); Assert.True(m.BeginRound(n, ["p"])); }
        Assert.False(m.BeginRound(25, ["p"])); m.EndRound(24); Assert.False(m.View("p", true)!.CanPurchase);
    }
    [Fact] public void Stale_transaction_cannot_charge_again_and_next_purchase_still_needs_enough_coupons()
    {
        var m = Match(); var v = m.View("p", true)!;
        Assert.False(m.Purchase("p", "bogus", v.Revision, true).Success);
        Assert.False(m.Purchase("p", RandomCatalog.Reload, v.Revision, false).Success);
        Assert.True(m.Purchase("p", RandomCatalog.Reload, v.Revision, true).Success);
        Assert.False(m.Purchase("p", RandomCatalog.Medkit, v.Revision, true).Success);
        Assert.False(m.Purchase("p", RandomCatalog.Medkit, m.View("p", true)!.Revision, true).Success);
        Assert.Equal(0, m.View("p", true)!.Coupons);
    }
    [Fact] public void Exchange_escalates_only_after_success_and_resets_each_round()
    {
        var m = Match(); int money=499;
        bool Debit(int n) { if(money<n)return false; money-=n; return true; }
        var rev=m.View("p", true)!.Revision;
        var denied = m.Exchange("p", rev, true, Debit);
        Assert.False(denied.Success);
        Assert.Contains("需要 $500", denied.Message);
        Assert.Equal(499, money);
        Assert.Equal(1,m.View("p",true)!.Coupons);
        money=3000; Assert.True(m.Exchange("p",rev,true,Debit).Success);
        Assert.Equal(2500,money);
        Assert.False(m.Exchange("p",rev,true,Debit).Success);
        Assert.True(m.Exchange("p",m.View("p",true)!.Revision,true,Debit).Success); Assert.Equal(1500,money);
        Assert.True(m.Exchange("p",m.View("p",true)!.Revision,true,Debit).Success); Assert.Equal(0,money);
        m.EndRound(1); m.BeginRound(2,["p"]); m.EndRound(2); m.BeginRound(3,["p"]);
        money=500;
        Assert.True(m.Exchange("p",m.View("p",true)!.Revision,true,Debit).Success);
        Assert.Equal(0,money);
    }
    [Fact] public void Reroll_never_overlaps_and_small_pool_does_not_charge()
    {
        var m=Match(); Assert.False(m.View("p",true)!.CanReroll);
        Assert.False(m.Reroll("p",m.View("p",true)!.Revision,true).Success); Assert.Equal(1,m.View("p",true)!.Coupons);
        var cards=Enumerable.Range(1,6).Select(i=>new BuffDefinition("k"+i,"D-"+i,"卡"+i,"防御","简","详",1)).ToArray();
        m=new RandomMatch(cards, roundCoupons: 1);m.Start();m.BeginRound(1,["p"]);var before=m.View("p",true)!;
        Assert.True(m.Reroll("p",before.Revision,true).Success);var after=m.View("p",true)!;
        Assert.Empty(before.Offers.Select(x => x.Key).Intersect(after.Offers.Select(x => x.Key)));
        Assert.Equal(1, after.Coupons);
        Assert.True(m.Reroll("p", after.Revision, true).Success);
        after = m.View("p", true)!;
        Assert.Equal(0, after.Coupons);
        var denied = m.Reroll("p", after.Revision, true);
        Assert.False(denied.Success);
        Assert.Contains("强化券不足：需要 2 张", denied.Message);
        Assert.Equal(after.Revision, m.View("p", true)!.Revision);
    }
    [Fact] public void Unique_and_max_level_leave_pool_and_overview_counts_distinct_cards()
    {
        var m=Match();Buy(m,RandomCatalog.Ghost);m.EndRound(1);m.BeginRound(2,["p"]);
        Assert.Equal(2,m.View("p",true)!.Offers.Count);
        for(int round=2;round<=4;round++){Buy(m,RandomCatalog.Reload);m.EndRound(round);m.BeginRound(round+1,["p"]);}
        var v=m.View("p",true)!;Assert.Single(v.Offers);Assert.Equal(2,v.Owned.Count);
        Assert.Equal(3,v.Owned.Single(c=>c.Key==RandomCatalog.Reload).Level);
        Assert.Equal((20, 100), m.ReloadRecovery("p", true));
    }
    [Theory]
    [InlineData(1, 0, 15)]
    [InlineData(2, 10, 100)]
    [InlineData(3, 20, 100)]
    public void A_real_reload_recovers_at_the_current_level_with_no_round_quota(int level, int health, int armor)
    {
        var m = Match();
        Assert.Equal((0, 0), m.ReloadRecovery("p", true));
        m.ObservePlayer(new("p", "玩家", 2));
        Assert.True(m.DebugChange(new("give", "p", RandomCatalog.Reload, level)).Success);
        Assert.Equal((0, 0), m.ReloadRecovery("p", false));
        Assert.Equal((health, armor), m.ReloadRecovery("p", true));
        Assert.Equal((health, armor), m.ReloadRecovery("p", true));
        Assert.Equal(0, m.Usage("p", RandomCatalog.Reload).Used);
        m.EndRound(1);
        Assert.Equal((0, 0), m.ReloadRecovery("p", true));
    }
    [Fact] public void Reload_observation_rejects_interruptions_and_scripted_refills()
    {
        var o=new ReloadObservation(10,90);Assert.False(o.Observe(10,90,true));Assert.True(o.Observe(30,70,false));
        o=new(10,90);Assert.False(o.Observe(10,90,true));Assert.False(o.Observe(10,90,false));Assert.True(o.Finished);Assert.False(o.Observe(30,70,false));
        o=new(10,90);Assert.False(o.Observe(30,90,true)); // scripted clip refill
        o=new(10,90);Assert.False(o.Observe(30,70,false)); // no native reload state
    }
    [Theory] [InlineData(49,true,64)] [InlineData(50,true,50)] [InlineData(0,true,0)] [InlineData(49,false,49)]
    public void Medkit_respects_source_alive_and_threshold(int hp,bool enemy,int expected)
    {var m=Match();Buy(m,RandomCatalog.Medkit);Assert.Equal(expected,m.HealAfterDamage("p",hp,100,enemy));}
    [Fact] public void Medkit_caps_health_and_upgrade_does_not_reset_used_charge()
    {var m=Match();Buy(m,RandomCatalog.Medkit);Assert.Equal(55,m.HealAfterDamage("p",49,55,true));Assert.Equal(10,m.HealAfterDamage("p",10,100,true));}
    [Fact] public void Ghost_requires_enemy_once_per_round_and_old_views_cannot_buy_after_restart()
    {
        var m=Match();Buy(m,RandomCatalog.Ghost);Assert.False(m.GhostOnDeath("p",false));Assert.True(m.GhostOnDeath("p",true));Assert.False(m.GhostOnDeath("p",true));
        var rev=m.View("p",true)!.Revision;m.Stop();Assert.Null(m.View("p",true));Assert.False(m.GhostOnDeath("p",true));
        m.Start();m.BeginRound(1,["p"]);Assert.False(m.Purchase("p",RandomCatalog.Reload,rev,true).Success);
    }
    [Fact] public void Fixed_rules_cannot_be_overridden_and_provider_hooks_are_complete()
    {
        int starts=0,stops=0;var p=new RandomGameModeProvider(()=>GameModeResult.Ok("ok"),()=>starts++,()=>stops++);
        var d=p.Descriptor;Assert.Equal("24",d.Cvars.Single(x=>x.Name=="mp_maxrounds").DefaultValue);
        Assert.False(GameModeCvarValidator.Validate(d,new Dictionary<string,string>{{"mp_maxrounds","13"}},true).Success);
        Assert.False(GameModeCvarValidator.Validate(d,new Dictionary<string,string>{{"mp_halftime","0"}},false).Success);
        var commands=new List<string>();var context=new GameModeRuntimeContext{ExecuteServerCommand=commands.Add,GetCurrentMap=()=>"custom",Notify=_=>{}};
        p.OnWarmupStarted(context);p.OnLiveStarted(context);p.OnStopped(context);Assert.Equal(1,starts);Assert.Equal(2,stops);Assert.Contains("mp_warmup_end",commands);
    }
    [Fact]
    public void Random_mode_uses_its_own_preset_for_voice_and_keeps_fixed_freeze_time()
    {
        var provider = new RandomGameModeProvider(() => GameModeResult.Ok("ok"), () => { }, () => { });
        Assert.Equal("default_random.cfg", provider.Descriptor.ConfigFileName);
        Assert.DoesNotContain(provider.Descriptor.Cvars, item => item.Name == "sv_voiceenable");
        var setting = provider.Descriptor.Cvars.Single(cvar => cvar.Name == "mp_freezetime");
        Assert.Equal("25", setting.DefaultValue);
        Assert.False(setting.WebEditable);
        Assert.False(setting.GameEditable);
        Assert.True(setting.RestoreOnStop);
    }

    [Theory]
    [InlineData("ammo_grenade_limit_total", "62")]
    [InlineData("ammo_grenade_limit_flashbang", "13")]
    [InlineData("ammo_grenade_limit_default", "13")]
    public void Engine_grenade_ceiling_leaves_room_for_personal_capacity_and_cannot_be_overridden_in_game(string name, string expected)
    {
        var provider = new RandomGameModeProvider(() => GameModeResult.Ok("ok"), () => { }, () => { });
        var setting = provider.Descriptor.Cvars.Single(cvar => cvar.Name == name);
        Assert.Equal(expected, setting.DefaultValue);
        Assert.False(setting.WebEditable);
        Assert.False(setting.GameEditable);
    }
    [Theory]
    [InlineData(-1, 0, 1, 1)]
    [InlineData(4, 2, 4, 2)]
    [InlineData(20, 10, 20, 10)]
    [InlineData(99, 22, 20, 10)]
    public void Random_grenade_supply_limit_checks_total_and_single_type_separately(
        int total, int perType, int expectedTotal, int expectedPerType)
    {
        Assert.Equal((expectedTotal, expectedPerType), RandomGrenadeCapacity.Limit(total, perType));
    }
    [Fact] public void Tracking_combat_events_does_not_mint_coupons_and_invalid_health_caps_do_not_charge()
    {
        var m=Match();m.Record("p","kill");m.Record("p","damage",500);m.Record("p","plant");
        Assert.Equal(1,m.View("p",true)!.Coupons);Buy(m,RandomCatalog.Medkit);
        Assert.Equal(40,m.HealAfterDamage("p",40,0,true)); // invalid cap must not consume a charge
        Assert.Equal(55,m.HealAfterDamage("p",40,100,true));
    }
}
