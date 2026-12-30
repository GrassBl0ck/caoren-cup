using Caoren;
using Caoren.AbilityMode;
using CaotaiCup.Contracts.MatchRuntime;
using Xunit;

namespace CaotaiCup.GamePlugin.Tests;

public sealed class IstaruWarmupTests
{
    [Fact]
    public void Rehearsal_uses_ten_private_seats_and_cannot_supply_a_live_history_or_ledger()
    {
        var live = new AbilityRewindHistory();
        var real = new AbilitySeatState(new AbilitySyncSeat
        {
            PlayerId = "istaru", SteamId = "live", AbilityId = "istaru", RosterTeam = "A", InitialSide = "CT"
        }, AbilityDefinitionCatalog.CreateProduction().Get("istaru"));
        real.SetCharge(14);
        real.CrossRoundState["wallet"] = "800";

        var plan = IstaruWarmup.Rehearse();
        Assert.Equal(10, plan.Players.Count);
        Assert.Equal(10, plan.Players.Select(target => target.Desired.ParticipantId).Distinct().Count());
        Assert.Contains(plan.Weapons, item => item.Recreate && !item.Desired.IsC4);
        Assert.Contains(plan.Weapons, item => item.Desired.IsC4 && !item.Recreate);
        Assert.Single(plan.RemoveWeapons);
        Assert.Equal("snow_golem", Assert.Single(plan.SnowKicks).CasterSeatId);
        var caster = Assert.Single(plan.Players, target => target.Desired.RoleId == "istaru").Desired;
        Assert.Equal(2000, caster.Money);
        Assert.Equal("2000", caster.Role.CrossRound[SeatEconomyLedger.BalanceStateKey]);
        Assert.Null(live.Find(plan.Round, 15_000));
        Assert.Equal(14, real.Charge);
        Assert.Equal("800", Assert.Single(real.CrossRoundState).Value);
        Assert.False(real.AbilityUsedThisRound);
        Assert.NotSame(caster.Role.CrossRound, IstaruWarmup.Rehearse().Players[0].Desired.Role.CrossRound);
    }

    [Fact]
    public void Preparation_selects_nested_cast_methods_and_managed_wrappers_without_invoking_them()
    {
        var names = new HashSet<string>();
        CounterStrikeAbilityRuntimeAdapter.PrepareRewindMethods(CancellationToken.None, handle =>
        {
            var method = System.Reflection.MethodBase.GetMethodFromHandle(handle)!;
            names.Add($"{method.DeclaringType!.Name}:{method.Name}");
        });
        Assert.Contains("IstaruLife:.ctor", names);
        Assert.Contains("IstaruItem:get_Weapon", names);
        Assert.Contains(names, name => name.Contains("<UseUltimate>"));

        names.Clear();
        CounterStrikeAbilityRuntimeAdapter.PrepareIstaruWrappers(CancellationToken.None, handle =>
        {
            var method = System.Reflection.MethodBase.GetMethodFromHandle(handle)!;
            Assert.NotNull(method.GetMethodBody());
            names.Add(method.Name);
        });
        Assert.Contains("TraceHullShape", names);
        Assert.Contains("get_ObserverPawn", names);
        Assert.DoesNotContain(names, name => name.StartsWith("set_", StringComparison.Ordinal));
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        CounterStrikeAbilityRuntimeAdapter.PrepareIstaruWrappers(stop.Token, _ => Assert.Fail());
    }

    [Fact]
    public void A_short_warmup_is_skipped_once_and_the_next_match_can_still_prepare()
    {
        var preparation = new IstaruWarmup();
        preparation.Run("short", TimeSpan.FromMilliseconds(100));
        Assert.True(preparation.Pending);
        Assert.False(preparation.CanStart("short"));
        preparation.Run("short", TimeSpan.FromSeconds(20));
        Assert.True(preparation.Pending);
        Assert.True(preparation.CanStart("normal"));
        preparation.Run("normal", TimeSpan.FromSeconds(20));
        Assert.False(preparation.Pending);
        Assert.False(preparation.CanStart("normal"));
        Assert.False(preparation.CanStart("another"));
        Assert.True(new IstaruWarmup().CanStart("another"));
    }

    [Fact]
    public void Only_the_matching_initial_hosted_warmup_can_prepare()
    {
        var now = DateTimeOffset.UnixEpoch.AddDays(2);
        var state = new AbilityMatchState(new AbilitySyncConfig { MatchId = "match", Revision = 2 },
            AbilityDefinitionCatalog.CreateProduction());
        var warmup = MatchRuntimeSnapshot.Empty with
        {
            MatchId = state.MatchId, Revision = state.Revision, Stage = MatchStage.Warmup,
            WarmupEndsAtUnixMs = now.AddSeconds(7).ToUnixTimeMilliseconds()
        };
        Assert.Equal(TimeSpan.FromSeconds(7), IstaruWarmup.HostedTime(state, warmup, now));
        foreach (var stage in Enum.GetValues<MatchStage>().Where(stage => stage != MatchStage.Warmup))
            Assert.Null(IstaruWarmup.HostedTime(state, warmup with { Stage = stage }, now));
        Assert.Null(IstaruWarmup.HostedTime(state, warmup with { Revision = 1 }, now));
        Assert.Null(IstaruWarmup.HostedTime(state, warmup with { MatchId = "other" }, now));
        Assert.Null(IstaruWarmup.HostedTime(state, warmup with { WarmupEndsAtUnixMs = null }, now));
        Assert.Null(IstaruWarmup.HostedTime(state, warmup with { CompletedRounds = 1 }, now));
        Assert.Null(IstaruWarmup.HostedTime(state, warmup with { CurrentRoundKey = "round" }, now));
        state.Lifecycle = AbilityRuntimeLifecycle.Running;
        Assert.Null(IstaruWarmup.HostedTime(state, warmup, now));
        state.Lifecycle = AbilityRuntimeLifecycle.Armed;
        state.CurrentRoundKey = "restored-round";
        Assert.Null(IstaruWarmup.HostedTime(state, warmup, now));
    }
}
