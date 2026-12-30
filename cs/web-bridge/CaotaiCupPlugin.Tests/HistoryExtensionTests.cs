using System.Text.Json;
using CaotaiCup.Contracts;
using Xunit;
using Bridge = CaotaiCupPlugin.CaotaiCupPlugin;

namespace CaotaiCupPlugin.Tests;

public sealed class HistoryExtensionTests
{
    [Fact]
    public void Chaos_metrics_keep_bridge_evidence_without_mutating_either_source()
    {
        var common = new Dictionary<string, long> { ["changedSide"] = 1, ["cashSpent"] = 500, ["mvp"] = 1 };
        var specific = new Dictionary<string, long> { ["chaosBlindKills"] = 2, ["changedSide"] = 0 };
        var result = Bridge.ProjectMetrics("chaos", common, specific);
        Assert.Equal(2, result["chaosBlindKills"]);
        Assert.Equal(1, result["changedSide"]);
        Assert.Equal(500, result["cashSpent"]);
        Assert.Equal(1, result["mvp"]);
        Assert.Equal(3, common.Count);
        Assert.Equal(2, specific.Count);
        Assert.Same(common, Bridge.ProjectMetrics("chaos", common, null));
        Assert.Same(specific, Bridge.ProjectMetrics("random", common, specific));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Conversion_death_counts_against_guard_in_either_hook_order(bool deathFirst)
    {
        var log = new InfectionParticipation();
        log.Join(3, 0);
        log.Damage(45);
        if (deathFirst) log.Death();
        log.Convert(6, deathFirst);
        if (!deathFirst) log.Death();
        log.Convert(6, true); // duplicate notification
        log.EffectiveKill(); // simultaneous guard kill, credited by mode
        log.Respawn();
        log.Damage(20);
        log.Kill();
        log.InfectedOpponent();
        log.Leave(12);
        log.Join(2, 18);
        log.Leave(23);
        Assert.Equal(3, log.Segments.Count);
        Assert.Equal(17, log.Segments.Sum(s => s.To - s.From));
        Assert.Equal((3, 45, 1, 1), (log.Segments[0].Side, log.Segments[0].Damage,
            log.Segments[0].Deaths, log.Segments[0].EffectiveKills));
        Assert.Equal((2, 20, 1, 1, 1, 0), (log.Segments[1].Side, log.Segments[1].Damage, log.Segments[1].Kills,
            log.Segments[1].Infections, log.Segments[1].Revives, log.Segments[1].Deaths));
    }

    [Fact]
    public void Purchase_and_zero_cost_spend_describe_only_observed_amounts()
    {
        var buy = new PointTransaction("buyer", 2, "购点", 1200, 1, 2, 4500, 3300);
        var spend = new PointTransaction("buyer", 2, "随机消耗", 0, 2, 2, PauseRequested:true);
        var a = JsonSerializer.SerializeToElement(Bridge.ProjectTransaction(buy, 3), JsonSerializerOptions.Web);
        var b = JsonSerializer.SerializeToElement(Bridge.ProjectTransaction(spend, 9), JsonSerializerOptions.Web);
        Assert.Equal(1200, a.GetProperty("moneyBefore").GetInt32()-a.GetProperty("moneyAfter").GetInt32());
        Assert.Equal(2, a.GetProperty("balanceAfter").GetInt32());
        Assert.True(b.GetProperty("pauseRequested").GetBoolean());
        Assert.Equal(0, b.GetProperty("value").GetInt32());
        Assert.False(b.TryGetProperty("skillApplied",out _));
    }

    [Fact]
    public void Rehearsals_do_not_publish_or_change_live_ledger()
    {
        int calls=0;
        void Record(PointTransaction entry)
        {
            if (entry.Actor.StartsWith("warmup")) calls++;
        }
        MatchJournal.Transaction+=Record;
        try
        {
            Bridge.RehearseHistory();
            Bridge.RehearseHistory();
            Assert.Equal(0, calls);
        }
        finally { MatchJournal.Transaction-=Record; }
    }
}
