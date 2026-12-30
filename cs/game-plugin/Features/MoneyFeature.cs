using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Events;
using CounterStrikeSharp.API.Modules.Utils;
using CounterStrikeSharp.API.Modules.Admin;
using System;
using System.Collections.Generic;

namespace CaotaiCup.Features;

public partial class MoneyFeature : ICaorenFeature
{
    public string FeatureName => "Money Multiplier (经济倍率)";

    private CaotaiCupPlugin _plugin = null!;
    private MoneySettings _settings = null!;
    private readonly Dictionary<uint, int> _moneyBeforeDeath = new();
    private readonly Dictionary<uint, Action> _pendingAwards = new();

    private void CancelAwards()
    {
        _moneyBeforeDeath.Clear();
        _pendingAwards.Clear();
    }

    public void Init(CaotaiCupPlugin plugin)
    {
        _plugin = plugin;

        // 注册整合型控制台指令
        plugin.AddCommand("css_cash", "设置经济倍率: css_cash <t/ct/all/0> <倍数> [1/0回合奖励]", OnCommandCash);

        plugin.RegisterListener<Listeners.OnMapEnd>(CancelAwards);
        plugin.RegisterEventHandler<EventRoundStart>((_, _) =>
        {
            CancelAwards();
            return HookResult.Continue;
        });

        // 事件监听
        plugin.RegisterEventHandler<EventPlayerDeath>(OnPlayerDeathPre, HookMode.Pre);
        plugin.RegisterEventHandler<EventPlayerDeath>(OnPlayerDeathPost, HookMode.Post);
        plugin.RegisterEventHandler<EventRoundEnd>(OnRoundEnd, HookMode.Pre);
    }

    public void OnConfigParsed(CaotaiCup.CaotaiCupConfig config)
    {
        CancelAwards();
        _settings = config.Money;
    }

    public void OnUnload() => CancelAwards();

    public void SetEnabled(bool enabled)
    {
        CancelAwards();
        _settings.Enabled = enabled;
    }

    // --- 核心指令逻辑 ---

    private void OnCommandCash(CCSPlayerController? player, CommandInfo info)
    {
        if (player != null && !AdminManager.PlayerHasPermissions(player, "@css/root"))
        {
            CaotaiCupUtils.PrintToChat(player, "你没有权限使用此指令。");
            return;
        }

        if (info.ArgCount == 1)
        {
            PrintUsage(player);
            return;
        }

        string arg1 = info.GetArg(1).ToLower();

        // 1. 一键禁用
        if (arg1 == "0" || arg1 == "off")
        {
            if (info.ArgCount != 2)
            {
                PrintUsage(player);
                return;
            }

            _plugin.TakeOverTemporary("cash");
            SetEnabled(false);
            _plugin.SaveConfig();
            CaotaiCupUtils.PrintToChatAll(CaotaiCupUtils.FormatChangeMessage("模块控制", FeatureName, $"{ChatColors.Red}已禁用"));
            return;
        }

        // 2. 参数解析
        if (info.ArgCount is < 3 or > 4)
        {
            PrintUsage(player);
            return;
        }

        string target = arg1;
        if (target != "t" && target != "ct" && target != "all")
        {
            PrintUsage(player);
            return;
        }

        if (!CaotaiCupUtils.TryParseOptionalFloat(info.GetArg(2), _settings.Multiplier, out float multiplier) || multiplier < 0)
        {
            PrintUsage(player);
            return;
        }

        bool enableRoundBonus = false;
        if (info.ArgCount >= 4)
        {
            var roundArg = info.GetArg(3);
            if (roundArg == "-") enableRoundBonus = _settings.EnableRoundBonus;
            else if (int.TryParse(roundArg, out int rbInt) && rbInt is 0 or 1) enableRoundBonus = rbInt == 1;
            else { PrintUsage(player); return; }
        }

        // 应用配置 (后覆盖机制)
        _plugin.TakeOverTemporary("cash");
        CancelAwards();
        _settings.Target = target;
        _settings.Multiplier = multiplier;
        _settings.EnableRoundBonus = enableRoundBonus;
        _settings.Enabled = true;

        _plugin.SaveConfig();

        string roundStr = enableRoundBonus ? "包含回合奖励" : "仅击杀奖励";
        CaotaiCupUtils.PrintToChatAll($" {ChatColors.Green}[草台杯]{ChatColors.Default} {FeatureName} 启用! 阵营:{ChatColors.Green}{target.ToUpper()}{ChatColors.Default} | 获得金钱变为 {multiplier}倍 ({roundStr})");
    }

    private static void PrintUsage(CCSPlayerController? player) =>
        CaotaiCup.Contracts.CaotaiCupCommandHelp.Reply(player, "/cash");

    // --- 游戏逻辑 1: 击杀奖励 ---

    private HookResult OnPlayerDeathPre(EventPlayerDeath @event, GameEventInfo info)
    {
        if (!_settings.Enabled || _settings.Multiplier == 1.0f) return HookResult.Continue;

        var killer = @event.Attacker;
        // 如果自杀或没有击杀者，不处理
        if (killer == null || !killer.IsValid || killer == @event.Userid) return HookResult.Continue;

        // 判断阵营
        if (!IsTarget(killer)) return HookResult.Continue;

        uint id = killer.EntityHandle.Raw;
        FinishPending(id);
        _moneyBeforeDeath.Remove(id);
        if (_bonus != null && killer.TeamNum == @event.Userid?.TeamNum) return HookResult.Continue;
        var services = killer.InGameMoneyServices;
        if (services != null)
        {
            _moneyBeforeDeath[id] = services.Account;
        }

        return HookResult.Continue;
    }

    private HookResult OnPlayerDeathPost(EventPlayerDeath @event, GameEventInfo info)
    {
        if (!_settings.Enabled || _settings.Multiplier == 1.0f) return HookResult.Continue;

        var killer = @event.Attacker;
        if (killer == null || !killer.IsValid || killer == @event.Userid) return HookResult.Continue;
        if (!IsTarget(killer)) return HookResult.Continue;

        if (_moneyBeforeDeath.Remove(killer.EntityHandle.Raw, out int beforeMoney))
            ScheduleAward(killer, beforeMoney, 0.1f, "击杀奖励");

        return HookResult.Continue;
    }

    // 同一玩家的两个余额差窗口不能重叠。下一笔奖励开始前先结清上一笔，
    // 让新快照包含已补发的差额，原定时器随后只能跳过。
    private void FinishPending(uint id)
    {
        if (_pendingAwards.Remove(id, out var finish)) finish();
    }

    private void ScheduleAward(CCSPlayerController player, int beforeMoney, float delay, string reason)
    {
        uint id = player.EntityHandle.Raw;
        byte team = player.TeamNum;
        float multiplier = _settings.Multiplier;
        Action finish = () =>
        {
            if (!_settings.Enabled || !player.IsValid || player.EntityHandle.Raw != id ||
                player.TeamNum != team || !IsTarget(player)) return;

            var result = ApplyMultiplierFromActualAward(player, beforeMoney, multiplier);
            if (result.Changed)
                PrintCashAdjustment(player, reason, result.BaseAward, multiplier, result.ActualDelta, result.NewMoney);
        };
        _pendingAwards[id] = finish;
        _plugin.AddTimer(delay, () =>
        {
            if (_pendingAwards.TryGetValue(id, out var pending) && ReferenceEquals(pending, finish))
                FinishPending(id);
        });
    }

    private HookResult OnRoundEnd(EventRoundEnd @event, GameEventInfo info)
    {
        if (!_settings.Enabled || _settings.Multiplier == 1.0f) return HookResult.Continue;

        // 即便只开击杀倍率，也不能把随后发放的胜负奖金算进末杀。
        foreach (var id in _pendingAwards.Keys.ToArray()) FinishPending(id);

        int winnerTeam = @event.Winner;
        if (!_settings.EnableRoundBonus || winnerTeam is not (2 or 3)) return HookResult.Continue;

        foreach (var player in Utilities.GetPlayers())
        {
            if (player == null || !player.IsValid || player.TeamNum < 2 ||
                player.InGameMoneyServices == null || !IsTarget(player)) continue;

            string reason = player.TeamNum == winnerTeam ? "回合胜利奖励" : "回合失败奖励";
            ScheduleAward(player, player.InGameMoneyServices.Account, 0.5f, reason);
        }

        return HookResult.Continue;
    }

    // --- 辅助函数 ---

    private bool IsTarget(CCSPlayerController player)
    {
        if (_settings.Target == "all") return true;
        if (_settings.Target == "t" && player.Team == CsTeam.Terrorist) return true;
        if (_settings.Target == "ct" && player.Team == CsTeam.CounterTerrorist) return true;
        return false;
    }

    private CashAdjustmentResult ApplyMultiplierFromActualAward(CCSPlayerController player, int beforeMoney, float multiplier)
    {
        var services = player.InGameMoneyServices;
        if (services == null) return CashAdjustmentResult.NoChange;

        int current = services.Account;
        int actualAward = current - beforeMoney;
        if (actualAward == 0) return CashAdjustmentResult.NoChange;

        // 差额 = 游戏实际已经发的钱 * (倍率 - 1)
        double extra = Math.Round(actualAward * (multiplier - 1.0f));
        if (extra == 0) return CashAdjustmentResult.NoChange;

        // 先限幅再转整数，避免大倍率溢出后把正奖励清零。
        int newMoney = (int)Math.Clamp(current + extra, 0d, GetMaxMoney());

        int actualDelta = newMoney - current;
        if (actualDelta == 0) return CashAdjustmentResult.NoChange;

        if (_bonus!=null && actualDelta>0) TrackBonus(player,current,actualDelta);
        services.Account = newMoney;
        Utilities.SetStateChanged(player, "CCSPlayerController", "m_pInGameMoneyServices");
        return new CashAdjustmentResult(true, actualAward, actualDelta, newMoney);
    }

    private static int GetMaxMoney()
    {
        try
        {
            var cvar = ConVar<int>.Find("mp_maxmoney");
            int value = cvar?.Value ?? 16000;
            return Math.Max(0, value);
        }
        catch
        {
            return 16000;
        }
    }

    private static void PrintCashAdjustment(CCSPlayerController player, string reason, int baseAmount, float multiplier, int actualDelta, int newMoney)
    {
        string sign = actualDelta > 0 ? "+" : "-";
        int absDelta = Math.Abs(actualDelta);

        CaotaiCupUtils.PrintToChat(
            player,
            $"{ChatColors.Green}[Cash]{ChatColors.Default} {reason}倍率生效：基础 ${baseAmount}，倍率 {multiplier:0.###}x，本次修正 {sign}${absDelta}，当前金钱 ${newMoney}"
        );
    }

    private readonly record struct CashAdjustmentResult(bool Changed, int BaseAward, int ActualDelta, int NewMoney)
    {
        public static CashAdjustmentResult NoChange => new(false, 0, 0, 0);
    }

    // --- 接口实现 ---

    public string GetHelpEntry()
    {
        return $" {ChatColors.Green}/cash{ChatColors.Default} : 查看并设置 经济倍率 模块";
    }

    public string GetStatusInfo()
    {
        if (!_settings.Enabled) return $"Cash: {ChatColors.Red}已禁用{ChatColors.Default}";
        string roundInfo = _settings.EnableRoundBonus ? "含回合奖" : "仅击杀";
        return $"Cash: {ChatColors.Green}启用{ChatColors.Default} | 目标:{_settings.Target.ToUpper()} | 倍数:{_settings.Multiplier}x ({roundInfo})";
    }

    public string? GetPublicConfigInfo()
    {
        if (!_settings.Enabled || _settings.Multiplier == 1.0f) return null;
        string target = _settings.Target == "all" ? "全员" : $"{_settings.Target.ToUpper()} 阵营";
        string range = _settings.EnableRoundBonus ? "一切收入" : "击杀收入";
        return $"[经济变动] {target} 的{range}变为 {_settings.Multiplier} 倍。";
    }

    public string GetFeatureDescription()
    {
        return " [Cash] 修改比赛获得的金钱倍率。\n" +
               " - 默认只修改击杀获得的奖励倍率。\n" +
               " - 开启回合奖励修改后，每回合结束时结算的胜负奖金也会翻倍。";
    }
}
