using CaorenCup.Gamemodes.Chaos;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class ChaosHistoryTests
{
    [Theory]
    [InlineData(2, "throws", 11, "chaosThrows", 11, "道具投掷")]
    [InlineData(2, "grenade", 2, "chaosGrenadeKills", 2, "投掷物击杀")]
    [InlineData(4, "shots", 66, "chaosSpeedShots", 66, "加速开火")]
    [InlineData(6, "blindKills", 3, "chaosBlindKills", 3, "黑屏击杀")]
    [InlineData(8, "ramImpacts", 5, "chaosRamImpacts", 5, "冲击触发")]
    [InlineData(9, "rewinds", 7, "chaosRewinds", 7, "成功回溯")]
    [InlineData(13, "trap", 2, "chaosTraps", 2, "脚印弹敌")]
    [InlineData(13, "trapped", 5, "chaosTrapped", 5, "踩中敌印")]
    [InlineData(13, "boost", 1, "chaosBoosts", 1, "脚印借力")]
    [InlineData(16, "cloakTime", 2.375, "chaosCloakMs", 2375, "隐身")]
    [InlineData(16, "cloakCost", 1200, "chaosCloakCost", 1200, "隐身租金")]
    public void Only_live_evidence_for_the_played_game_is_snapshotted(int game, string key, double count,
        string field, long expected, string label)
    {
        var evidence = new ChaosEvidence(game, "bomb", []) { Carnival = true };
        var row = evidence.Get("alpha", "甲", 2);
        row.Add("carnival." + key, 20);
        Assert.Null(row.Report(game, "bomb", false).Metrics);
        evidence.Carnival = false;
        Assert.Same(row, evidence.Get("alpha", "甲", 2));
        Assert.Equal(0, row.Report(game, "bomb", false).Metrics![field]);
        row.Add("controlled", 25);
        row.Add(key, count);
        var result = row.Report(game, "bomb", true);
        row.Add(key, 100);
        Assert.Equal(expected, result.Metrics![field]);
        Assert.Contains(label, result.Detail);
        Assert.Equal(3, result.Team);
        Assert.DoesNotContain("controlled", result.Metrics.Keys);
        Assert.Null(row.Report(3, "bomb", true).Metrics);
    }

    [Fact]
    public void First_kill_is_not_zero_when_absent_and_streak_stops_at_death()
    {
        var row = new ChaosLine("alpha", "甲", 3) { PlayedLive = true };
        Assert.DoesNotContain("chaosFirstKillMs", row.Report(4, "bomb", false).Metrics!.Keys);
        row.EnemyKill(2.125, true, false);
        row.EnemyKill(3.5, false, false);
        row.CurrentStreak = 0;
        row.EnemyKill(4.5, false, true);
        Assert.Equal(3, row.Kills);
        Assert.Equal(2125, row.Report(4, "bomb", false).Metrics!["chaosFirstKillMs"]);
        Assert.Equal(1, row.Report(6, "bomb", false).Metrics!["chaosBlindKills"]);
        Assert.Equal(1, row.Report(8, "bomb", false).Metrics!["chaosRamKills"]);
        Assert.Equal(2, row.Report(9, "kills", false).Metrics!["chaosStreak"]);
    }
}
