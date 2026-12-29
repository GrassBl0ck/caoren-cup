using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Utils;
using CounterStrikeSharp.API.Modules.Admin;
using System;
using System.Collections.Generic;

namespace CaorenCup.Features;

public class DamageFeature : ICaorenFeature
{
    public string FeatureName => "Damage Control (伤害与锁血)";

    private CaorenCupPlugin _plugin = null!;
    private DamageSettings _settings = null!;
    internal bool ChaosWindow { private get; set; }

    private readonly DamageLossWindow _damageWindow = new();

    public void Init(CaorenCupPlugin plugin)
    {
        _plugin = plugin;

        // 注册整合型指令
        plugin.AddCommand("css_dmg", "伤害控制: css_dmg <t/ct/all/0> <倍率/-> <上限Cap> <时间窗口秒>", OnCommandDmg);

        // The damage listener and its generated delegate run even with the feature disabled.
        new WarmupPlan([], typeof(DamageFeature)).LimitTo(typeof(DamageFeature),
            nameof(OnPlayerTakeDamagePre), nameof(OnPlayerTakeDamagePreCore), nameof(OnPlayerHurt)).PrepareImmediately();

        // 拦截基础伤害 (处理易伤与防猝死)
        plugin.RegisterListener<Listeners.OnPlayerTakeDamagePre>(OnPlayerTakeDamagePre);

        // 监听最终伤害 (处理精准锁血返还)
        plugin.RegisterEventHandler<EventPlayerHurt>(OnPlayerHurt);

        // 回合开始清理累积数据
        plugin.RegisterEventHandler<EventRoundStart>(OnRoundStart);
        plugin.RegisterEventHandler<EventPlayerDeath>((e, _) =>
        {
            if (e.Userid is { IsValid: true } victim) _damageWindow.Remove(victim.PlayerPawn.Raw);
            return HookResult.Continue;
        });
    }

    public void OnConfigParsed(CaorenCup.CaorenCupConfig config)
    {
        _settings = config.Damage;
    }

    public void OnUnload()
    {
        _damageWindow.Clear();
    }

    public void SetEnabled(bool enabled)
    {
        _settings.Enabled = enabled;
        if (!enabled) _damageWindow.Clear();
    }

    // --- 核心指令逻辑 ---

    private void OnCommandDmg(CCSPlayerController? player, CommandInfo info)
    {
        string target = info.ArgCount >= 2 ? info.GetArg(1).ToLowerInvariant() : "";
        bool stop = info.ArgCount == 2 && target is "0" or "off";
        float multiplier = _settings.Multiplier;
        int cap = _settings.Cap;
        float window = _settings.CapWindow;
        if (!stop && (info.ArgCount != 5 || target is not ("t" or "ct" or "all")
            || !CaorenCupUtils.TryParseOptionalFloat(info.GetArg(2), _settings.Multiplier, out multiplier) || multiplier < 0
            || (info.GetArg(2).Trim() != "-" && !float.IsFinite(multiplier))
            || !CaorenCupUtils.TryParseOptionalInt(info.GetArg(3), _settings.Cap, out cap) || cap < 0
            || !CaorenCupUtils.TryParseOptionalFloat(info.GetArg(4), _settings.CapWindow, out window) || window <= 0
            || (info.GetArg(4).Trim() != "-" && !float.IsFinite(window))))
        {
            PrintUsage(player);
            return;
        }
        if (player != null && !AdminManager.PlayerHasPermissions(player, "@css/root"))
        {
            CaorenCupUtils.PrintToChat(player, "你没有权限使用此指令。");
            return;
        }
        if (stop)
        {
            _plugin.TakeOverTemporary("damage");
            SetEnabled(false);
            _plugin.SaveConfig();
            CaorenCupUtils.PrintToChatAll(CaorenCupUtils.FormatChangeMessage("模块控制", FeatureName, $"{ChatColors.Red}已禁用"));
            return;
        }

        // 应用配置 (后覆盖机制)
        _plugin.TakeOverTemporary("damage");
        _settings.Target = target;
        _settings.Multiplier = multiplier;
        _settings.Cap = cap;
        _settings.CapWindow = window;
        _settings.Enabled = true;

        _plugin.SaveConfig();
        _damageWindow.Clear(); // 切换设置时清空旧的累积数据

        string multStr = multiplier == 1.0f ? "正常" : $"{multiplier}x";
        string capStr = cap == 0 ? "无限制" : $"{cap}HP / {window}秒";

        CaorenCupUtils.PrintToChatAll($" {ChatColors.Green}[草台杯]{ChatColors.Default} {FeatureName} 启用!");
        CaorenCupUtils.PrintToChatAll($" 目标:{ChatColors.Green}{target.ToUpper()}{ChatColors.Default} | 易伤:{multStr} | 锁血上限:{capStr}");
    }

    private void PrintUsage(CCSPlayerController? player)
    {
        CaorenCup.Contracts.CaorenCupCommandHelp.Reply(player, "/dmg");
        CaorenCup.Contracts.CaorenCupCommandHelp.ReplyLine(player, $"当前状态：{GetStatusInfo()}");
    }

    // --- 游戏核心逻辑 ---

    private HookResult OnRoundStart(EventRoundStart @event, GameEventInfo info)
    {
        _damageWindow.Clear();
        return HookResult.Continue;
    }

    // 【第一层防线】处理倍率，并防止爆头溢出致死
    private HookResult OnPlayerTakeDamagePre(CCSPlayerPawn pawn, CTakeDamageInfo info)
        => _plugin.MeasurePerformance(
            "Damage.OnPlayerTakeDamagePre",
            () => OnPlayerTakeDamagePreCore(pawn, info));

    internal static float ScaledDamage(float damage, float multiplier) =>
        Math.Min(float.MaxValue, damage * multiplier);

    private HookResult OnPlayerTakeDamagePreCore(CCSPlayerPawn pawn, CTakeDamageInfo info)
    {
        if (!_settings.Enabled) return HookResult.Continue;

        if (pawn.Controller.Value is not { IsValid: true } controller ||
            !IsTarget(controller.As<CCSPlayerController>())) return HookResult.Continue;

        // 1. 应用易伤倍率。若开启 /hpcap，只限制“倍率额外增加”的那部分伤害，不吞掉原版基础伤害。
        if (Math.Abs(_settings.Multiplier - 1.0f) > 0.01f)
        {
            float baseDamage = info.Damage;
            float scaledDamage = ScaledDamage(baseDamage, _settings.Multiplier);

            if (CaorenCupUtils.IsHpCapEnabled(_plugin) && _settings.Multiplier > 1.0f)
            {
                float extraDamage = scaledDamage - baseDamage;
                float maxExtraDamage = pawn.Health - _plugin.Config.HpCap.Min - baseDamage;
                scaledDamage = baseDamage + Math.Max(0, Math.Min(extraDamage, maxExtraDamage));
            }

            info.Damage = scaledDamage;
        }

        // 2. 伤害窗口保护 (仅处理 Cap > 0 的情况)
        if (_settings.Cap > 0)
        {
            uint life = pawn.EntityHandle.Raw;
            float now = Server.CurrentTime;

            int remainingQuota = _damageWindow.Remaining(life, now, _settings.Cap, _settings.CapWindow);

            if (remainingQuota <= 0)
            {
                info.Damage = 0;
            }
            else
            {
                int minHp = CaorenCupUtils.GetHpCapMin(_plugin, ChaosWindow ? 0 : 1);
                float maxHealthLoss = Math.Max(0, pawn.Health - minHp);
                float allowedFinalDamage = Math.Min(remainingQuota, maxHealthLoss);

                if (allowedFinalDamage <= 0)
                {
                    info.Damage = 0;
                }
                else
                {
                    if (info.Damage > allowedFinalDamage)
                    {
                        info.Damage = allowedFinalDamage;
                    }
                }
            }
        }

        return HookResult.Continue;
    }

    // 【第二层防线】绝对精准的数值返还
    private HookResult OnPlayerHurt(EventPlayerHurt @event, GameEventInfo info)
    {
        if (!_settings.Enabled || _settings.Cap <= 0) return HookResult.Continue;

        var victim = @event.Userid;
        if (victim == null || !victim.IsValid || !IsTarget(victim)) return HookResult.Continue;

        var pawn = victim.PlayerPawn.Value;
        if (pawn == null) return HookResult.Continue;

        int dmg = @event.DmgHealth; // 这是经过引擎所有倍率(包括爆头)计算后的最终扣血量
        if (dmg <= 0) return HookResult.Continue;

        uint life = pawn.EntityHandle.Raw;
        float now = Server.CurrentTime;

        int remaining = _damageWindow.Remaining(life, now, _settings.Cap, _settings.CapWindow);
        if (dmg > remaining)
        {
            int excess = dmg - remaining;

            if (excess > 0 && pawn.Health > 0)
            {
                int restored = (int)Math.Min(int.MaxValue, (long)pawn.Health + excess);
                CaorenCupUtils.ApplyModuleHealth(_plugin, pawn, restored);
            }

            // 累积量封顶
            dmg -= excess;
        }

        if (dmg > 0)
        {
            _damageWindow.Record(life, now, dmg);
        }

        return HookResult.Continue;
    }

    private bool IsTarget(CCSPlayerController player)
    {
        if (_settings.Target == "all") return player.Team is CsTeam.Terrorist or CsTeam.CounterTerrorist;
        if (_settings.Target == "t" && player.Team == CsTeam.Terrorist) return true;
        if (_settings.Target == "ct" && player.Team == CsTeam.CounterTerrorist) return true;
        return false;
    }

    // --- 接口实现 ---

    public string GetHelpEntry()
    {
        return $" {ChatColors.Green}/dmg{ChatColors.Default} : 查看并设置 伤害倍率与锁血 模块";
    }

    public string GetStatusInfo()
    {
        if (!_settings.Enabled) return $"Damage: {ChatColors.Red}已禁用{ChatColors.Default}";
        string capInfo = _settings.Cap > 0 ? $"上限:{_settings.Cap}HP/{_settings.CapWindow}s" : "无锁血";
        return $"Damage: {ChatColors.Green}启用{ChatColors.Default} | 目标:{_settings.Target.ToUpper()} | 易伤:{_settings.Multiplier}x | {capInfo}";
    }

    public string? GetPublicConfigInfo()
    {
        if (!_settings.Enabled) return null;
        string target = _settings.Target == "all" ? "全员" : $"{_settings.Target.ToUpper()} 阵营";

        List<string> desc = new();
        if (_settings.Multiplier != 1.0f) desc.Add($"受到 {_settings.Multiplier} 倍真实伤害");
        if (_settings.Cap > 0) desc.Add($"在 {_settings.CapWindow} 秒内最多损失 {_settings.Cap} 点生命值");

        if (desc.Count == 0) return null;
        return $"[异变体质] {target} {string.Join("，且", desc)}。";
    }

    public string GetFeatureDescription()
    {
        return " [Damage Scaler] 全局修改玩家受伤倍率以及时间窗口内的受伤上限。\n";

    }
}

internal sealed class DamageLossWindow
{
    // Use the complete pawn handle to separate bot identities and new lives.
    private readonly Dictionary<uint, Queue<(float Time, int HealthLoss)>> _byLife = [];

    internal int Remaining(uint life, float now, int cap, float seconds)
    {
        if (!_byLife.TryGetValue(life, out var hits)) return cap;
        while (hits.TryPeek(out var oldest) && now - oldest.Time >= seconds) hits.Dequeue();
        if (hits.Count == 0) _byLife.Remove(life);
        return Math.Max(0, cap - hits.Sum(hit => hit.HealthLoss));
    }

    internal void Record(uint life, float now, int healthLoss)
    {
        if (!_byLife.TryGetValue(life, out var hits)) _byLife.Add(life, hits = new());
        hits.Enqueue((now, healthLoss));
    }

    internal void Remove(uint life) => _byLife.Remove(life);
    internal void Clear() => _byLife.Clear();
}
