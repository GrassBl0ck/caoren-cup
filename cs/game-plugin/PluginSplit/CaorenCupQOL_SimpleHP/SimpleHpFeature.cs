using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Events;
using CounterStrikeSharp.API.Modules.Utils;
using CounterStrikeSharp.API.Modules.Admin;
using System;
using System.Collections.Generic;
using System.Text;
using CaorenCup.Contracts;

namespace CaorenCup.QOL.SimpleHP;

public sealed class CaorenCupSimpleHpPlugin : BasePlugin
{
    public override string ModuleName => "Caotai Cup Simple HP";
    public override string ModuleVersion => "2.10.0";
    public override string ModuleAuthor => "Graslock + AI";
    private const string FeatureName = "Simple HP (伤害查询)";
    private const string ChatShortcut = ".hp";
    private const string QueryHint = $"/cchp（简写 {ChatShortcut}）";

    private ICaorenCupCoreApi Core => CaorenCupCoreAccess.TryGet()
        ?? throw new InvalidOperationException("Caotai Cup Core is unavailable.");
    private SimpleHpSettings _settings = null!;
    private readonly HpShortcutGuard _hpShortcuts = new();

    // 伤害数据存储：AttackerIndex -> VictimIndex -> Info
    private Dictionary<int, Dictionary<int, DamageInfo>> _damageData = new();

    private class DamageInfo
    {
        public int Hits { get; set; }
        public int Damage { get; set; }
    }

    public override void Load(bool hotReload)
    {
        // 管理员控制指令
        AddCommand("css_hp_set", "设置HP模块: css_hp_set <t/ct/all/0> [1/0必须死亡]", OnCommandHpSet);

        const string queryDescription = $"{QueryHint}：查询本回合造成的伤害";
        AddCommand("css_cchp", queryDescription, OnCommandHpQuery);
        AddCommand("css_crhp", queryDescription, OnCommandHpQuery);

        // 事件监听
        new WarmupPlan([], typeof(CaorenCupSimpleHpPlugin))
            .LimitTo(typeof(CaorenCupSimpleHpPlugin), nameof(OnPlayerHurt)).PrepareImmediately();
        RegisterEventHandler<EventPlayerHurt>(OnPlayerHurt);
        RegisterEventHandler<EventRoundStart>(OnRoundStart);
        AddCommandListener("say", TrackHpShortcut, HookMode.Pre);
        // CSS 按委托跟踪卸载，两条聊天监听使用不同的委托。
        AddCommandListener("say_team", (player, info) => TrackHpShortcut(player, info), HookMode.Pre);
        AddCommandListener("css_hp", FilterHpShortcut, HookMode.Pre);
        RegisterEventHandler<EventPlayerChat>(OnPlayerChat);
    }

    public override void OnAllPluginsLoaded(bool hotReload)
    {
        _ = Core;
        _settings = Core.Config.SimpleHp;
        CaorenCupModuleRegistry.Register(new CaorenCupModuleDescriptor(
            this, "simplehp", FeatureName, "SimpleHpFeature",
            GetHelpEntry, GetStatusInfo, GetFeatureDescription, GetPublicConfigInfo,
            () => SetEnabled(false)));
    }

    public override void Unload(bool hotReload)
    {
        _damageData.Clear();
        CaorenCupModuleRegistry.Unregister(this);
    }

    private void SetEnabled(bool enabled)
    {
        _settings.Enabled = enabled;
        if (!enabled) _damageData.Clear();
    }

    // --- 管理员指令逻辑 ---

    private void OnCommandHpSet(CCSPlayerController? player, CommandInfo info)
    {
        if (player != null && !AdminManager.PlayerHasPermissions(player, "@css/root"))
        {
            CaorenCupChat.PrintToChat(player, "你没有权限使用此指令。");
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
            SetEnabled(false);
            Core.SaveConfig();
            CaorenCupChat.PrintToChatAll(CaorenCupChat.FormatChangeMessage("模块控制", FeatureName, $"{ChatColors.Red}已禁用"));
            return;
        }

        // 2. 参数解析
        string target = arg1;
        if (target != "t" && target != "ct" && target != "all")
        {
            if (player != null) CaorenCupChat.PrintToChat(player, "无效的阵营，请使用 t, ct 或 all。");
            return;
        }

        bool mustBeDead = true;
        if (info.ArgCount >= 3)
        {
            if (int.TryParse(info.GetArg(2), out int deadInt)) mustBeDead = (deadInt == 1);
        }

        // 应用配置
        _settings.Target = target;
        _settings.MustBeDead = mustBeDead;
        _settings.Enabled = true;

        Core.SaveConfig();

        string deadStr = mustBeDead ? "必须死亡后查询" : "随时可查询";
        CaorenCupChat.PrintToChatAll($" {ChatColors.Green}[草台杯]{ChatColors.Default} {FeatureName} 启用! 允许阵营:{ChatColors.Green}{target.ToUpper()}{ChatColors.Default} ({deadStr})");
        CaorenCupChat.PrintToChatAll($" {ChatColors.Default}输入 {ChatColors.Green}{QueryHint}{ChatColors.Default} 可查看本回合伤害。");
    }

    private void PrintUsage(CCSPlayerController? player)
    {
        if (player == null) return;
        CaorenCupChat.PrintToChat(player, "=== Simple HP 指令说明 ===");
        CaorenCupChat.PrintToChat(player, $" {ChatColors.Green}/hp_set 0{ChatColors.Default} : 一键禁用查询功能");
        CaorenCupChat.PrintToChat(player, $" {ChatColors.Green}/hp_set <t/ct/all> [1/0是否必须死后查询]{ChatColors.Default}");
        CaorenCupChat.PrintToChat(player, $" 示例：/hp_set all 1 → 双方玩家阵亡后可用 {QueryHint} 查询伤害。");
        CaorenCupChat.PrintToChat(player, $" 当前状态: {GetStatusInfo()}");
    }

    // --- 游戏数据记录逻辑 ---

    private HookResult OnRoundStart(EventRoundStart @event, GameEventInfo info)
    {
        _damageData.Clear();
        return HookResult.Continue;
    }

    private HookResult OnPlayerHurt(EventPlayerHurt @event, GameEventInfo info)
    {
        if (!_settings.Enabled) return HookResult.Continue;

        var attacker = @event.Attacker;
        var victim = @event.Userid;

        if (attacker == null || victim == null || !attacker.IsValid || !victim.IsValid) return HookResult.Continue;
        if (attacker.IsBot && victim.IsBot) return HookResult.Continue;
        if (attacker.Index == victim.Index) return HookResult.Continue;
        if (attacker.TeamNum == victim.TeamNum) return HookResult.Continue; // 不记录友伤

        int attIdx = (int)attacker.Index;
        int vicIdx = (int)victim.Index;

        if (!_damageData.ContainsKey(attIdx)) _damageData[attIdx] = new Dictionary<int, DamageInfo>();
        if (!_damageData[attIdx].ContainsKey(vicIdx)) _damageData[attIdx][vicIdx] = new DamageInfo();

        int dmg = @event.DmgHealth;
        if (dmg < 0) dmg = 0; // 防止负面伤害(回血)干扰统计

        _damageData[attIdx][vicIdx].Hits++;
        _damageData[attIdx][vicIdx].Damage += dmg;

        return HookResult.Continue;
    }

    // --- 玩家查询逻辑 ---

    private void OnCommandHpQuery(CCSPlayerController? player, CommandInfo info)
    {
        if (player != null) PerformHpQuery(player);
    }

    // .hp 是聊天简写；/hp 属于管理员设置血量的命令。
    internal static bool IsQueryShortcut(string? text) =>
        string.Equals(text?.Trim(), ChatShortcut, StringComparison.OrdinalIgnoreCase);

    // CSS 会把 .hp 和 /hp 都分发成 css_hp。保留原频道消息和原查询事件，
    // 只拦下本次 .hp 额外触发的无参管理员命令。
    private HookResult TrackHpShortcut(CCSPlayerController? player, CommandInfo info)
    {
        if (player is not null)
            _hpShortcuts.ObserveChat(player.Slot, Server.TickCount, info.ArgCount == 2 ? info.GetArg(1) : null);
        return HookResult.Continue;
    }

    private HookResult FilterHpShortcut(CCSPlayerController? player, CommandInfo info)
    {
        if (player is not null && _hpShortcuts.Consume(player.Slot, Server.TickCount, info.CallingContext, info.ArgCount))
            return HookResult.Handled;
        return HookResult.Continue;
    }

    private HookResult OnPlayerChat(EventPlayerChat @event, GameEventInfo info)
    {
        if (!_settings.Enabled || !IsQueryShortcut(@event.Text))
            return HookResult.Continue;

        var player = Utilities.GetPlayerFromUserid(@event.Userid);
        if (player is { IsValid: true })
            AddTimer(0.1f, () =>
            {
                if (player.IsValid) PerformHpQuery(player);
            });
        return HookResult.Continue;
    }

    private void PerformHpQuery(CCSPlayerController player)
    {
        if (!_settings.Enabled) return;

        // 1. 检查队伍权限
        if (!IsTarget(player))
        {
            CaorenCupChat.PrintToChat(player, "你的队伍目前不允许使用伤害查询功能。");
            return;
        }

        // 2. 检查死亡状态
        if (_settings.MustBeDead && player.PawnIsAlive)
        {
            CaorenCupChat.PrintToChat(player, "必须在死亡后才能查询伤害数据。");
            return;
        }

        int pIdx = (int)player.Index;
        if (!_damageData.ContainsKey(pIdx) || _damageData[pIdx].Count == 0)
        {
            CaorenCupChat.PrintToChat(player, "本回合未对任何敌人造成伤害。");
            return;
        }

        var targets = _damageData[pIdx];
        bool foundAny = false;
        StringBuilder sb = new StringBuilder();

        CaorenCupChat.PrintToChat(player, "=== 本回合伤害报告 ===");

        foreach (var kvp in targets)
        {
            int vicIdx = kvp.Key;
            var dmgInfo = kvp.Value;
            var victim = Utilities.GetPlayerFromIndex(vicIdx);

            if (victim != null && victim.IsValid)
            {
                bool isAlive = victim.PawnIsAlive;
                if (!_settings.ShowKilled && !isAlive) continue;

                int currentHp = 0;
                if (isAlive && victim.PlayerPawn.Value != null)
                {
                    currentHp = victim.PlayerPawn.Value.Health;
                    if (currentHp < 0) currentHp = 0;
                }

                sb.Clear();
                sb.Append(" 命中 ");

                string name = _settings.ShowId ? $"{ChatColors.Red}{victim.PlayerName}{ChatColors.Default}" : "敌人";
                sb.Append(name);

                if (_settings.ShowHits) sb.Append($" {ChatColors.Green}{dmgInfo.Hits}{ChatColors.Default}次");
                if (_settings.ShowDmg) sb.Append($"，共 {ChatColors.Green}{dmgInfo.Damage}{ChatColors.Default}伤害");

                if (_settings.ShowHp)
                {
                    if (isAlive) sb.Append($"，剩余 {ChatColors.Green}{currentHp}{ChatColors.Default} HP");
                    else sb.Append($"，{ChatColors.Red}已阵亡{ChatColors.Default}");
                }

                CaorenCupChat.PrintToChat(player, sb.ToString());
                foundAny = true;
            }
        }

        if (!foundAny)
        {
            CaorenCupChat.PrintToChat(player, "本回合没有符合显示条件的伤害记录。");
        }
    }

    private bool IsTarget(CCSPlayerController player)
    {
        if (_settings.Target == "all") return true;
        if (_settings.Target == "t" && player.Team == CsTeam.Terrorist) return true;
        if (_settings.Target == "ct" && player.Team == CsTeam.CounterTerrorist) return true;
        return false;
    }

    // --- 接口实现 ---

    public string GetHelpEntry()
    {
        return $" {ChatColors.Green}/hp_set{ChatColors.Default} : 管理员设置伤害查询模块";
    }

    public string GetStatusInfo()
    {
        if (!_settings.Enabled) return $"SimpleHp: {ChatColors.Red}已禁用{ChatColors.Default}";
        string deadInfo = _settings.MustBeDead ? "死后可查" : "随时可查";
        return $"SimpleHp: {ChatColors.Green}启用{ChatColors.Default} | 允许:{_settings.Target.ToUpper()} | 条件:{deadInfo}";
    }

    public string? GetPublicConfigInfo()
    {
        if (!_settings.Enabled) return null;
        string target = _settings.Target == "all" ? "全员" : $"{_settings.Target.ToUpper()} 阵营";
        string cond = _settings.MustBeDead ? "被击杀后" : "随时";
        return $"[伤害查询] {target} {cond}输入 {QueryHint} 查看造成的伤害。";
    }

    public string GetFeatureDescription()
    {
        return " [Simple HP] 伤害信息查询功能。\n" +
               $" - 允许查询时，在聊天框输入 {QueryHint} 查看本回合对敌人造成的伤害。\n" +
               " - 可以统计命中次数、造成的总伤害，以及敌人剩余的血量。";
    }
}

internal sealed class HpShortcutGuard
{
    private readonly Dictionary<int, int> _pendingTicks = new();

    public void ObserveChat(int slot, int tick, string? text)
    {
        if (CaorenCupSimpleHpPlugin.IsQueryShortcut(text))
            _pendingTicks[slot] = tick;
        else
            _pendingTicks.Remove(slot);
    }

    public bool Consume(int slot, int tick, CommandCallingContext context, int argCount) =>
        context == CommandCallingContext.Chat && argCount == 1 &&
        _pendingTicks.Remove(slot, out var sentAt) && sentAt == tick;
}
