using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Events;
using CounterStrikeSharp.API.Modules.Utils;
using System;
using System.Collections.Generic;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("CaorenCup.GamePlugin.Tests")]

namespace CaorenCup.Gamemodes.Unbalanced;

internal sealed class SkillPoints(Random? random = null)
{
    private bool _modeActive;
    private bool _enabled;

    private readonly Dictionary<ulong, int> _purchases = [];

    internal static int PointPrice(int teammates, int opponents) =>
        1200 + 200 * Math.Max(0, teammates - opponents);

    internal bool TryPurchase(ulong steamId, int price, int balance, Action<int> setBalance)
    {
        var used = _purchases.GetValueOrDefault(steamId);
        if (used >= 2 || balance < price) return false;
        setBalance(balance - price);
        _purchases[steamId] = used + 1;
        return true;
    }

    // 运行时数据（不保存到 Config，重启重置）
    private int _pointsT = 0;
    private int _pointsCT = 0;

    // 本回合消耗记录
    private int _spentRoundT = 0;
    private int _spentRoundCT = 0;

    private enum RoundSpendMode { None, Fixed, Random }
    private RoundSpendMode _roundModeT = RoundSpendMode.None;
    private RoundSpendMode _roundModeCT = RoundSpendMode.None;

    private readonly Random _rng = random ?? new();

    public void Init(BasePlugin plugin)
    {
        // 注册事件
        plugin.RegisterEventHandler<EventRoundStart>(OnRoundStart);
        plugin.RegisterEventHandler<EventPlayerChat>(OnPlayerChat);

        // === 唯一核心指令 ===
        plugin.AddCommand("css_sp", "技能点控制系统", OnCommandSp);
    }

    public void EnterMode()
    {
        ExitMode();
        _modeActive = true;
        _enabled = true;
    }

    public void BeginLive()
    {
        ResetRound();
    }

    private void ResetRound()
    {
        _spentRoundT = _spentRoundCT = 0;
        _roundModeT = _roundModeCT = RoundSpendMode.None;
        _purchases.Clear();
    }

    public void ExitMode()
    {
        _modeActive = false;
        SetEnabled(false);
        ResetRound();
    }

    internal void SetEnabled(bool enabled)
    {
        _enabled = enabled;
        // A mid-round toggle only clears balances, not the per-round limits.
        if (!enabled) _pointsT = _pointsCT = 0;
    }

    internal static bool TryParseAdjustment(string input, out int value, out bool relative)
    {
        var token = input.Trim();
        relative = token.StartsWith('+') || token.StartsWith('-');
        return int.TryParse(token, out value);
    }

    // --- 集成指令处理器 ---
    private void OnCommandSp(CCSPlayerController? player, CommandInfo info)
    {
        if (!_modeActive)
        {
            CaorenCupChat.Reply(player, "技能点仅在非对称竞技中可用。");
            return;
        }

        bool isChatCommand = info.CallingContext == CommandCallingContext.Chat;
        string arg1 = info.ArgCount >= 2 ? info.GetArg(1).ToLowerInvariant() : string.Empty;

        if (player != null && (info.ArgCount == 1 || IsPlayerAction(isChatCommand, arg1)))
        {
            HandlePlayerAction(player, arg1, info.ArgCount);
            return;
        }

        if (player != null && !AdminManager.PlayerHasPermissions(player, "@css/root"))
        {
            CaorenCupChat.PrintToChat(player, "无权限执行此指令。");
            return;
        }

        // 服务端控制台仍可查两队总点数。
        if (info.ArgCount == 1)
        {
            CaorenCupCommandHelp.Reply(player, "/sp");
            CaorenCupChat.Reply(player, $"技能点{(_enabled ? "已开启" : "已关闭")}：T {_pointsT}，CT {_pointsCT}。");
            return;
        }

        if ((arg1 is "0" or "off" or "false" or "1" or "on" or "true" or "swap") && info.ArgCount != 2)
        {
            CaorenCupCommandHelp.Reply(player, "/sp");
            return;
        }

        if (arg1 == "0" || arg1 == "off" || arg1 == "false")
        {
            SetEnabled(false);
            MatchJournal.Adjust("unbalanced", "技能点系统关闭，双方余额清零");
            CaorenCupChat.PrintToChatAll($"\u0002已禁用\u0001 技能点系统，当前点数已清空。");
            return;
        }

        if (arg1 == "1" || arg1 == "on" || arg1 == "true")
        {
            SetEnabled(true);
            MatchJournal.Adjust("unbalanced", "技能点系统开启");
            CaorenCupChat.PrintToChatAll($"\u0004已启用\u0001 技能点系统。");
            return;
        }

        if (arg1 == "swap")
        {
            (_pointsT, _pointsCT) = (_pointsCT, _pointsT);
            MatchJournal.Adjust("unbalanced", $"交换余额：T {_pointsT}，CT {_pointsCT}");
            CaorenCupChat.PrintToChatAll($"\u0004[技能点]\u0001 已交换双方点数。当前 \u0007T={_pointsT}\u0001，\u000CCT={_pointsCT}");
            return;
        }

        if (arg1 == "t" || arg1 == "ct" || arg1 == "all")
        {
            if (info.ArgCount != 3)
            {
                CaorenCupCommandHelp.Reply(player, "/sp");
                return;
            }

            if (!TryParseAdjustment(info.GetArg(2), out int val, out bool isRelative))
            {
                CaorenCupCommandHelp.Reply(player, "/sp");
                return;
            }

            _enabled = true;

            if (arg1 == "t" || arg1 == "all")
                _pointsT = (int)Math.Clamp(isRelative ? (long)_pointsT + val : val, 0, int.MaxValue);

            if (arg1 == "ct" || arg1 == "all")
                _pointsCT = (int)Math.Clamp(isRelative ? (long)_pointsCT + val : val, 0, int.MaxValue);

            MatchJournal.Adjust("unbalanced", $"调整技能点后：T {_pointsT}，CT {_pointsCT}");
            string actionStr = isRelative ? $"变化为" : "设置为";
            CaorenCupChat.PrintToChatAll($"\u0004[技能点]\u0001 已将 \u0004{arg1.ToUpper()}\u0001 方点数{actionStr} -> \u0007T: {_pointsT} \u0001| \u000CCT: {_pointsCT}");
        }
        else
        {
            CaorenCupCommandHelp.Reply(player, "/sp");
        }
    }

    // --- 游戏逻辑 ---

    private HookResult OnRoundStart(EventRoundStart @event, GameEventInfo info)
    {
        if (_modeActive) ResetRound();
        return HookResult.Continue;
    }

    // 聊天中的 1 总是花点，管理端的控制台命令 css_sp 1 仍表示开启。
    internal static bool IsPlayerAction(bool fromChat, string action) =>
        fromChat && action is "buy" or "1" or "3" or "5" or "r" or "rand" or "random" or "?" or "help";

    private HookResult OnPlayerChat(EventPlayerChat @event, GameEventInfo info)
    {
        // 旧服没有注册句点前缀时才补处理；原生聊天指令之后也会收到同一个事件。
        string text = (@event.Text ?? string.Empty).Trim();
        if (!_modeActive || !text.StartsWith(".sp", StringComparison.OrdinalIgnoreCase) ||
            CoreConfig.PublicChatTrigger.Contains(".") || CoreConfig.SilentChatTrigger.Contains("."))
            return HookResult.Continue;

        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (!parts[0].Equals(".sp", StringComparison.OrdinalIgnoreCase)) return HookResult.Continue;
        var action = parts.Length > 1 ? parts[1].ToLowerInvariant() : "";
        if (parts.Length > 1 && !IsPlayerAction(true, action)) return HookResult.Continue;
        var player = Utilities.GetPlayerFromUserid(@event.Userid);
        if (player != null)
            HandlePlayerAction(player, action, parts.Length);
        return HookResult.Continue;
    }

    private void HandlePlayerAction(CCSPlayerController player, string action, int count)
    {
        if (!player.IsValid) return;
        if (!_enabled)
        {
            CaorenCupChat.Reply(player, "技能点系统当前未启用。");
            return;
        }
        if (player.TeamNum != (int)CsTeam.Terrorist && player.TeamNum != (int)CsTeam.CounterTerrorist)
        {
            CaorenCupChat.PrintToChat(player, "加入 T 或 CT 阵营后才能使用技能点。");
            return;
        }
        if (action == "buy")
        {
            if (count == 2) HandleBuyCommand(player);
            else CaorenCupChat.Reply(player, "用法：/sp buy，每次购买 1 点。");
            return;
        }
        if (count != 2 || action is "?" or "help")
        {
            int myPoints = (player.TeamNum == (int)CsTeam.Terrorist) ? _pointsT : _pointsCT;
            CaorenCupChat.PrintToChat(player, $"你所在阵营剩余技能点: \u0004{myPoints}");
            CaorenCupChat.PrintToChat(player, "花点: \u0004/sp 1 \u0001或 \u0004/sp 3 \u0001或 \u0004/sp 5 \u0001或 \u0004/sp r");
            CaorenCupChat.PrintToChat(player, "买点：/sp buy 由本人付款，为全队买 1 点，当回合可用，每人每回合限购 2 点。");
            return;
        }

        ProcessSpRequest(player, action);
    }

    private void ProcessSpRequest(CCSPlayerController player, string arg)
    {
        int teamNum = player.TeamNum;
        if (teamNum != (int)CsTeam.Terrorist && teamNum != (int)CsTeam.CounterTerrorist) return;

        string teamName = (teamNum == (int)CsTeam.Terrorist) ? "\u0007T\u0001" : "\u000CCT\u0001";
        int curPoints = (teamNum == (int)CsTeam.Terrorist) ? _pointsT : _pointsCT;
        int spentRound = (teamNum == (int)CsTeam.Terrorist) ? _spentRoundT : _spentRoundCT;
        RoundSpendMode mode = (teamNum == (int)CsTeam.Terrorist) ? _roundModeT : _roundModeCT;

        int roundLimit = 5;
        int remainRound = roundLimit - spentRound;
        bool isRandom = (arg == "rand" || arg == "r" || arg == "random");
        int cost = 0;

        if (isRandom && mode == RoundSpendMode.Fixed) { CaorenCupChat.PrintToChat(player, "\u0002本回合已使用固定点数，不能混用随机。"); return; }
        if (!isRandom && mode == RoundSpendMode.Random) { CaorenCupChat.PrintToChat(player, "\u0002本回合已使用随机点数，不能混用固定。"); return; }
        if (isRandom && mode == RoundSpendMode.Random) { CaorenCupChat.PrintToChat(player, "\u0002本回合已随机过一次，不可重复。"); return; }

        if (isRandom)
        {
            if (remainRound <= 0) { CaorenCupChat.PrintToChat(player, "\u0002本回合限额已满。"); return; }
            cost = _rng.Next(0, remainRound + 1);
        }
        else
        {
            if (!int.TryParse(arg, out cost)) { CaorenCupChat.PrintToChat(player, "\u0002无效数值。"); return; }
            if (cost != 1 && cost != 3 && cost != 5) { CaorenCupChat.PrintToChat(player, "\u0002只能使用 1, 3, 5 或 rand。"); return; }
            if (cost > remainRound) { CaorenCupChat.PrintToChat(player, $"\u0002本回合剩余限额不足 (剩{remainRound})。"); return; }
        }

        if (curPoints < cost) { CaorenCupChat.PrintToChat(player, $"\u0002阵营总点数不足 (剩{curPoints})。"); return; }

        if (teamNum == (int)CsTeam.Terrorist) { _pointsT -= cost; _spentRoundT += cost; _roundModeT = isRandom ? RoundSpendMode.Random : RoundSpendMode.Fixed; }
        else { _pointsCT -= cost; _spentRoundCT += cost; _roundModeCT = isRandom ? RoundSpendMode.Random : RoundSpendMode.Fixed; }

        var spend = new PointTransaction(player.SteamID.ToString(), teamNum,
            isRandom ? "随机消耗" : "定额消耗", cost, curPoints, curPoints - cost);
        string typeStr = isRandom ? "随机" : cost.ToString();
        CaorenCupChat.PrintToChatAll($"\u0004[技能点]\u0001 {teamName}方 \u0004{player.PlayerName}\u0001 消耗 \u0002{typeStr}\u0001 点技能！(实扣:{cost})");
        CaorenCupChat.PrintToChatAll($"\u0001该阵营剩余: \u0004{(teamNum == 2 ? _pointsT : _pointsCT)}\u0001 | 本回合已用: \u0004{(teamNum == 2 ? _spentRoundT : _spentRoundCT)}\u0001/5");

        var pauseCommand = CaorenCupCoreAccess.TryGet()?.Config.SkillPoints.AutoPauseCommand;
        try
        {
            if (!string.IsNullOrEmpty(pauseCommand))
            {
                Server.ExecuteCommand(pauseCommand);
                if (pauseCommand.Trim().Equals("mp_pause_match", StringComparison.OrdinalIgnoreCase))
                    spend = spend with { PauseRequested = true };
            }
        }
        finally { MatchJournal.Points(spend); }
    }

    private void HandleBuyCommand(CCSPlayerController player)
    {
        if (player.IsBot || player.SteamID == 0 || player.InGameMoneyServices is not { } money)
        {
            CaorenCupChat.Reply(player, "当前没有可用的个人账户。");
            return;
        }
        var isT = player.TeamNum == (int)CsTeam.Terrorist;
        ref int points = ref (isT ? ref _pointsT : ref _pointsCT);
        if (points == int.MaxValue)
        {
            CaorenCupChat.Reply(player, "本队技能点已满。");
            return;
        }

        int teammates = 0, opponents = 0;
        foreach (var other in Utilities.GetPlayers())
        {
            if (!other.IsValid || other.IsBot || other.IsHLTV || other.Team is not (CsTeam.Terrorist or CsTeam.CounterTerrorist))
                continue;
            if (other.TeamNum == player.TeamNum) teammates++;
            else opponents++;
        }

        int price = PointPrice(teammates, opponents);
        int before = money.Account;
        if (!TryPurchase(player.SteamID, price, before, balance => money.Account = balance))
        {
            CaorenCupChat.Reply(player, _purchases.GetValueOrDefault(player.SteamID) >= 2
                ? "本回合已买满 2 点。" : $"余额不足，本次购买需要 ${price}。");
            return;
        }
        points++;
        Utilities.SetStateChanged(player, "CCSPlayerController", "m_pInGameMoneyServices");
        MatchJournal.Points(new(player.SteamID.ToString(), player.TeamNum, "购点", price,
            points - 1, points, before, money.Account));
        CaorenCupChat.PrintToChatAll($"{ChatColors.Green}[技能点]{ChatColors.Default} {player.PlayerName} 花 ${price} 为 {(isT ? "T" : "CT")} 方购买 1 点，当前余额 {points} 点。");
    }
}
