using CaotaiCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Utils;
using CounterStrikeSharp.API.Modules.Events;
using System;

namespace CaotaiCup.Features;

public class KillHealFeature : ICaorenFeature
{
    public string FeatureName => "击杀状态变更 (KillHeal)";

    private KillHealSettings _settings = null!;
    private CaotaiCupPlugin _plugin = null!;

    public void Init(CaotaiCupPlugin plugin)
    {
        _plugin = plugin;
        _plugin.RegisterEventHandler<EventPlayerDeath>(OnPlayerDeath);

        // 注册核心集成指令
        _plugin.AddCommand("css_kh", "击杀状态变更控制", OnCommandKh);
    }

    public void OnConfigParsed(CaotaiCupConfig config)
    {
        _settings = config.KillHeal;
    }

    public void OnUnload() { }

    public void SetEnabled(bool enabled)
    {
        _settings.Enabled = enabled;
        _plugin.SaveConfig();
    }

    // --- 集成指令处理器 ---
    private void OnCommandKh(CCSPlayerController? player, CommandInfo info)
    {
        string[] args = Enumerable.Range(1, Math.Max(0, info.ArgCount - 1)).Select(info.GetArg).ToArray();
        if (!TryParseSettings(args, _settings.HealAmount, out int mode, out int amount))
        {
            CaotaiCupCommandHelp.Reply(player, "/kh");
            CaotaiCupCommandHelp.ReplyLine(player, $"当前状态：{GetStatusInfo()}");
            return;
        }
        if (player != null && !AdminManager.PlayerHasPermissions(player, "@css/root"))
        {
            CaotaiCupUtils.PrintToChat(player, "无权限执行此指令。");
            return;
        }
        if (mode == -1)
        {
            _plugin.TakeOverTemporary("kill");
            SetEnabled(false);
            CaotaiCupUtils.PrintToChatAll("\u0002已禁用\u0001 击杀状态变更模块。");
            return;
        }
        if (args.Length == 3)
            CaotaiCupCommandHelp.ReplyLine(player, "旧的区间参数已忽略；请用 /hpcap <下限> <上限> 设置血量上下限。");

        // 持久化保存
        _plugin.TakeOverTemporary("kill");
        _settings.Enabled = true;
        _settings.TargetMode = mode;
        _settings.HealAmount = amount;
        _plugin.SaveConfig();

        string actionType = amount >= 0 ? "回血" : "扣血";
        string capText = CaotaiCupUtils.IsHpCapEnabled(_plugin) ? $"/hpcap:{_plugin.Config.HpCap.Min}-{_plugin.Config.HpCap.Max}" : "默认范围:1-100";
        CaotaiCupUtils.PrintToChatAll($"击杀状态已更新 -> 目标: {GetModeString(mode)} | 击杀{actionType}: {amount}HP | {capText}");
    }

    internal static bool TryParseSettings(IReadOnlyList<string> args, int currentAmount, out int mode, out int amount)
    {
        mode = -1;
        amount = currentAmount;
        if (args.Count == 0 || args.Count > 3) return false;
        string target = args[0].ToLowerInvariant();
        if (target is "0" or "off" or "false") return args.Count == 1;
        mode = target switch { "all" => 0, "t" => 1, "ct" => 2, _ => -1 };
        if (mode == -1 || (args.Count >= 2 && !CaotaiCupUtils.TryParseOptionalInt(args[1], currentAmount, out amount)))
            return false;
        if (args.Count != 3) return true;
        // The old third argument was a numeric limit/range, ignored in favor of /hpcap.
        string legacyLimit = args[2].Trim();
        if (legacyLimit == "-" || int.TryParse(legacyLimit, out _)) return true;
        string[] bounds = legacyLimit.Split('-');
        return bounds.Length == 2 && int.TryParse(bounds[0], out _) && int.TryParse(bounds[1], out _);
    }

    // --- 游戏事件核心逻辑 ---
    private HookResult OnPlayerDeath(EventPlayerDeath @event, GameEventInfo info)
    {
        if (!_settings.Enabled || !IsSupportedTarget(_settings.TargetMode) || _settings.HealAmount == 0) return HookResult.Continue;

        var attacker = @event.Attacker;
        var victim = @event.Userid;

        if (attacker == null || !attacker.IsValid || attacker.IsBot) return HookResult.Continue;
        if (victim == null || !victim.IsValid) return HookResult.Continue;

        // 排除自杀和队友伤害
        if (attacker == victim) return HookResult.Continue;
        if (victim.TeamNum is not (2 or 3) || attacker.TeamNum == victim.TeamNum) return HookResult.Continue;

        if (!IsEligible(attacker)) return HookResult.Continue;

        ApplyHpChange(attacker);

        return HookResult.Continue;
    }

    private bool IsEligible(CCSPlayerController player) =>
        player.PawnIsAlive && MatchesTarget(_settings.TargetMode, player.TeamNum);

    private static bool IsSupportedTarget(int mode) => mode is 0 or 1 or 2;

    internal static bool MatchesTarget(int mode, int team) => mode switch
    {
        0 => team is (int)CsTeam.Terrorist or (int)CsTeam.CounterTerrorist,
        1 => team == (int)CsTeam.Terrorist,
        2 => team == (int)CsTeam.CounterTerrorist,
        _ => false
    };

    private void ApplyHpChange(CCSPlayerController player)
    {
        var pawn = player.PlayerPawn.Value;
        if (pawn == null || !pawn.IsValid) return;

        int currentHp = pawn.Health;
        int newHp = currentHp;

        if (_settings.HealAmount > 0)
        {
            // 回血逻辑：/hpcap 开启后由全局上限接管；未开启时默认 100。
            int effectiveMax = CaotaiCupUtils.GetHpCapMax(_plugin, 100);
            if (currentHp >= effectiveMax) return; // 已经满血或超血，不回
            newHp = (int)Math.Min((long)currentHp + _settings.HealAmount, effectiveMax);
        }
        else if (_settings.HealAmount < 0)
        {
            // 扣血逻辑：/hpcap 开启后由全局下限接管；未开启时默认 1。
            int effectiveMin = CaotaiCupUtils.GetHpCapMin(_plugin, 1);
            if (currentHp <= effectiveMin) return; // 已经跌破或等于下限，不扣
            newHp = Math.Max(currentHp + _settings.HealAmount, effectiveMin);
        }

        if (newHp != currentHp)
        {
            if (!CaotaiCupUtils.ApplyModuleHealth(_plugin, pawn, newHp)) return;
            newHp = pawn.Health;

            if (_settings.ShowMessage)
            {
                string sign = _settings.HealAmount > 0 ? "+" : "";
                string color = _settings.HealAmount > 0 ? "\u0004" : "\u0002"; // 回血绿，扣血红
                CaotaiCupUtils.PrintToChat(player, $"击杀结算: {color}{sign}{newHp - currentHp} HP \u0001(当前: {newHp})");
            }
        }
    }

    private string GetModeString(int mode) => mode switch { 0 => "所有人", 1 => "T方", 2 => "CT方", _ => "未知" };

    // --- 接口实现 ---
    public string GetHelpEntry() => "/kh - 击杀状态变更 (回血或扣血)";

    public string GetStatusInfo()
    {
        if (!_settings.Enabled) return "已禁用";
        if (!IsSupportedTarget(_settings.TargetMode)) return "未生效（目标已不受支持）";
        string action = _settings.HealAmount >= 0 ? "回血" : "扣血";
        string cap = CaotaiCupUtils.IsHpCapEnabled(_plugin) ? $"/hpcap:{_plugin.Config.HpCap.Min}-{_plugin.Config.HpCap.Max}" : "默认范围:1-100";
        return $"已开启 (对象:{GetModeString(_settings.TargetMode)}, {action}:{_settings.HealAmount}, {cap})";
    }

    public string? GetPublicConfigInfo()
    {
        if (!_settings.Enabled || !IsSupportedTarget(_settings.TargetMode) || _settings.HealAmount == 0) return null;
        string t = GetModeString(_settings.TargetMode);
        string action = _settings.HealAmount > 0 ? "恢复" : "损失";
        string cap = CaotaiCupUtils.IsHpCapEnabled(_plugin) ? $"血量控制在 {_plugin.Config.HpCap.Min}~{_plugin.Config.HpCap.Max} 之间" : "默认控制在 1~100 之间";
        return $"[击杀变更] {t}击杀敌人后将{action} {Math.Abs((long)_settings.HealAmount)}HP ({cap})";
    }

    public string GetFeatureDescription()
    {
        return "击杀时可回血或扣血。管理员用 /kh <t/ct/all> [血量变动]；/kh 0 关闭。\n" +
               "正数回血，负数扣血；省略数值或输入 - 保持当前数值。\n" +
               "血量上下限由 /hpcap 统一控制；未启用时默认上限 100、下限 1。";
    }
}
