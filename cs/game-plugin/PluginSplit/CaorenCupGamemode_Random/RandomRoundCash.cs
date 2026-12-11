using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Cvars;

namespace CaorenCup.Gamemodes.Random;

public static class RandomRoundCash
{
    public const int Payout = 5750;

    public static IReadOnlyList<GameModeCvarDefinition> ModeSettings { get; } =
    [
        Fixed("mp_startmoney", GameModeCvarType.Integer),
        Fixed("mp_teamcashawards", GameModeCvarType.Boolean),
        Fixed("cash_team_per_dead_enemy", GameModeCvarType.Integer),
        Fixed("cash_team_bonus_shorthanded", GameModeCvarType.Integer),
        Fixed("cash_player_killed_enemy_default", GameModeCvarType.Integer),
        Fixed("cash_player_killed_enemy_factor", GameModeCvarType.Decimal),
        Fixed("cash_player_bomb_planted", GameModeCvarType.Integer),
        Fixed("cash_player_bomb_defused", GameModeCvarType.Integer),
        Fixed("cash_player_get_killed", GameModeCvarType.Integer),
        Fixed("cash_player_respawn_amount", GameModeCvarType.Integer),
        Fixed("cash_player_interact_with_hostage", GameModeCvarType.Integer),
        Fixed("cash_player_rescued_hostage", GameModeCvarType.Integer)
    ];

    private static GameModeCvarDefinition Fixed(string name, GameModeCvarType type) =>
        new(name, type, "0", WebEditable: false, GameEditable: false);

    public static int EndBalance(int current, int walletLimit, int bonus = 0) =>
        (int)Math.Clamp((long)current + Payout + Math.Max(0, bonus), 0, Math.Max(0, walletLimit));
}

public sealed partial class CaorenCupRandomPlugin
{
    private void PayRoundCash()
    {
        var maximum = ConVar.Find("mp_maxmoney")?.GetPrimitiveValue<int>() ?? 16000;
        foreach (var player in Utilities.GetPlayers().Where(Participant))
        {
            if (player.InGameMoneyServices is not { } wallet) continue;
            var bonus = RandomReferenceRules.Salary(_match.Level(Id(player), ReferenceBuffs.Salary));
            var balance = RandomRoundCash.EndBalance(wallet.Account, maximum, bonus);
            SetWallet(player, wallet, balance);
        }
    }

    private static void SetWallet(CCSPlayerController player, CCSPlayerController_InGameMoneyServices wallet, int balance)
    {
        if (wallet.Account == balance) return;
        wallet.Account = balance;
        Utilities.SetStateChanged(player, "CCSPlayerController", "m_pInGameMoneyServices");
    }
}
