using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;

namespace CaorenCup.Gamemodes.Chaos;

public sealed partial class ChaosPlugin
{
    private sealed partial class Festival
    {
        // Keep scalar values, never native service pointers, across a pawn replacement.
        private static Action<CCSPlayerController> SaveStatistics(CCSPlayerController player)
        {
            var tracking = player.ActionTrackingServices!;
            var wallet = player.InGameMoneyServices!;
            var stats = tracking.MatchStats;
            var numRoundKills = tracking.NumRoundKills;
            var numRoundKillsHeadshots = tracking.NumRoundKillsHeadshots;
            var totalRoundDamageDealt = tracking.TotalRoundDamageDealt;
            var receivesMoneyNextRound = wallet.ReceivesMoneyNextRound;
            var moneyEarnedForNextRound = wallet.MoneyEarnedForNextRound;
            var totalCashSpent = wallet.TotalCashSpent;
            var cashSpentThisRound = wallet.CashSpentThisRound;
            var enemy5Ks = stats.Enemy5Ks;
            var enemy4Ks = stats.Enemy4Ks;
            var enemy3Ks = stats.Enemy3Ks;
            var enemyKnifeKills = stats.EnemyKnifeKills;
            var enemyTaserKills = stats.EnemyTaserKills;
            var enemy2Ks = stats.Enemy2Ks;
            var utility_Count = stats.Utility_Count;
            var utility_Successes = stats.Utility_Successes;
            var utility_Enemies = stats.Utility_Enemies;
            var flash_Count = stats.Flash_Count;
            var flash_Successes = stats.Flash_Successes;
            var healthPointsRemovedTotal = stats.HealthPointsRemovedTotal;
            var healthPointsDealtTotal = stats.HealthPointsDealtTotal;
            var shotsFiredTotal = stats.ShotsFiredTotal;
            var shotsOnTargetTotal = stats.ShotsOnTargetTotal;
            var i1v1Count = stats.I1v1Count;
            var i1v1Wins = stats.I1v1Wins;
            var i1v2Count = stats.I1v2Count;
            var i1v2Wins = stats.I1v2Wins;
            var entryCount = stats.EntryCount;
            var entryWins = stats.EntryWins;
            var killReward = stats.KillReward;
            var cashEarned = stats.CashEarned;
            var utilityDamage = stats.UtilityDamage;
            var enemiesFlashed = stats.EnemiesFlashed;
            var liveTime = stats.LiveTime;
            return current =>
            {
                var currentTracking = current.ActionTrackingServices!;
                var currentWallet = current.InGameMoneyServices!;
                var currentStats = currentTracking.MatchStats;
                currentTracking.NumRoundKills = numRoundKills;
                currentTracking.NumRoundKillsHeadshots = numRoundKillsHeadshots;
                currentTracking.TotalRoundDamageDealt = totalRoundDamageDealt;
                currentWallet.ReceivesMoneyNextRound = receivesMoneyNextRound;
                currentWallet.MoneyEarnedForNextRound = moneyEarnedForNextRound;
                currentWallet.TotalCashSpent = totalCashSpent;
                currentWallet.CashSpentThisRound = cashSpentThisRound;
                currentStats.Enemy5Ks = enemy5Ks;
                currentStats.Enemy4Ks = enemy4Ks;
                currentStats.Enemy3Ks = enemy3Ks;
                currentStats.EnemyKnifeKills = enemyKnifeKills;
                currentStats.EnemyTaserKills = enemyTaserKills;
                currentStats.Enemy2Ks = enemy2Ks;
                currentStats.Utility_Count = utility_Count;
                currentStats.Utility_Successes = utility_Successes;
                currentStats.Utility_Enemies = utility_Enemies;
                currentStats.Flash_Count = flash_Count;
                currentStats.Flash_Successes = flash_Successes;
                currentStats.HealthPointsRemovedTotal = healthPointsRemovedTotal;
                currentStats.HealthPointsDealtTotal = healthPointsDealtTotal;
                currentStats.ShotsFiredTotal = shotsFiredTotal;
                currentStats.ShotsOnTargetTotal = shotsOnTargetTotal;
                currentStats.I1v1Count = i1v1Count;
                currentStats.I1v1Wins = i1v1Wins;
                currentStats.I1v2Count = i1v2Count;
                currentStats.I1v2Wins = i1v2Wins;
                currentStats.EntryCount = entryCount;
                currentStats.EntryWins = entryWins;
                currentStats.KillReward = killReward;
                currentStats.CashEarned = cashEarned;
                currentStats.UtilityDamage = utilityDamage;
                currentStats.EnemiesFlashed = enemiesFlashed;
                currentStats.LiveTime = liveTime;
                Utilities.SetStateChanged(current, "CCSPlayerController", "m_pActionTrackingServices");
                Utilities.SetStateChanged(current, "CCSPlayerController", "m_pInGameMoneyServices");
            };
        }
    }
}
