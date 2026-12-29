using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Events;
using CounterStrikeSharp.API.Modules.Utils;
using CounterStrikeSharp.API.Modules.Admin;
using System;

namespace CaorenCup.Features;

public class FireHealFeature : ICaorenFeature
{
    public string FeatureName => "FireHeal (火疗与伤害修改)";

    private CaorenCupPlugin _plugin = null!;
    private FireHealSettings _settings = null!;

    public void Init(CaorenCupPlugin plugin)
    {
        _plugin = plugin;

        // 注册整合型控制台指令
        plugin.AddCommand("css_fh", "火疗/火焰伤害设置: css_fh <t/ct/all/0> <倍率>", OnCommandFh);

        // 伤害事件监听
        plugin.RegisterListener<Listeners.OnEntityTakeDamagePre>(OnTakeDamage);
    }

    public void OnConfigParsed(CaorenCup.CaorenCupConfig config)
    {
        _settings = config.FireHeal;
    }

    public void OnUnload()
    {
        // 无需清理 Timer
    }

    public void SetEnabled(bool enabled)
    {
        _settings.Enabled = enabled;
    }

    // --- 核心指令逻辑 ---

    private void OnCommandFh(CCSPlayerController? player, CommandInfo info)
    {
        string target = info.ArgCount >= 2 ? info.GetArg(1).ToLowerInvariant() : "";
        bool stop = info.ArgCount == 2 && target is "0" or "off";
        float scale = _settings.Scale;
        if (!stop && (info.ArgCount != 3 || target is not ("t" or "ct" or "all")
            || !CaorenCupUtils.TryParseOptionalFloat(info.GetArg(2), _settings.Scale, out scale)
            || (info.GetArg(2).Trim() != "-" && !float.IsFinite(scale))))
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
            _plugin.TakeOverTemporary("fire");
            SetEnabled(false);
            _plugin.SaveConfig();
            CaorenCupUtils.PrintToChatAll(CaorenCupUtils.FormatChangeMessage("模块控制", FeatureName, $"{ChatColors.Red}已禁用"));
            return;
        }

        _plugin.TakeOverTemporary("fire");
        _settings.Target = target;
        _settings.Scale = scale;
        _settings.Enabled = true;

        _plugin.SaveConfig();

        // 根据倍率生成直观的提示文本
        string effectDesc = scale switch
        {
            0 => $"{ChatColors.Green}免疫伤害",
            1 => $"{ChatColors.Default}正常伤害",
            < 0 => $"{ChatColors.Green}回血 {Math.Abs(scale)}x",
            > 0 => $"{ChatColors.Red}受到伤害 {scale}x",
            _ => $"{ChatColors.Default}未知效果"
        };

        CaorenCupUtils.PrintToChatAll($" {ChatColors.Green}[草台杯]{ChatColors.Default} {FeatureName} 启用! 目标:{ChatColors.Green}{target.ToUpper()}{ChatColors.Default} 效果:{effectDesc}{ChatColors.Default}");
    }

    private void PrintUsage(CCSPlayerController? player)
    {
        CaorenCup.Contracts.CaorenCupCommandHelp.Reply(player, "/fh");
        CaorenCup.Contracts.CaorenCupCommandHelp.ReplyLine(player, $"当前状态：{GetStatusInfo()}");
    }

    // 在引擎扣血前缩放火焰伤害，免疫与回血同样覆盖致命伤。

    private HookResult OnTakeDamage(CEntityInstance entity, CTakeDamageInfo damage)
    {
        if (!entity.IsValid || entity.DesignerName != "player") return HookResult.Continue;
        var pawn = entity.As<CCSPlayerPawn>();
        var victim = pawn.Controller.Value?.As<CCSPlayerController>();
        if (victim is not { IsValid: true } || !victim.PawnIsAlive) return HookResult.Continue;
        if (!IsFireDamage(damage.Inflictor.Value?.DesignerName)) return HookResult.Continue;

        var personal = CaorenCup.Contracts.CaorenCupPlayerEffectsAccess.Get(victim);
        if (personal is null && (!_settings.Enabled || !IsTarget(victim))) return HookResult.Continue;
        var scale = personal?.FireScale ?? _settings.Scale;
        if (scale < 0 && damage.Damage > 0)
        {
            int limit = CaorenCupUtils.GetHpCapMax(_plugin, pawn.MaxHealth);
            if (pawn.Health > 0 && pawn.Health < limit)
            {
                double healed = pawn.Health + Math.Round(damage.Damage * -scale);
                CaorenCupUtils.ApplyModuleHealth(_plugin, pawn, (int)Math.Min(healed, limit));
            }
        }
        damage.Damage = Math.Clamp(damage.Damage * scale, 0f, float.MaxValue);
        return HookResult.Continue;
    }

    private bool IsTarget(CCSPlayerController player)
    {
        if (_settings.Target == "all") return true;
        if (_settings.Target == "t" && player.Team == CsTeam.Terrorist) return true;
        if (_settings.Target == "ct" && player.Team == CsTeam.CounterTerrorist) return true;
        return false;
    }

    private static bool IsFireDamage(string? weaponName) =>
        weaponName?.ToLowerInvariant() is "inferno" or "molotov_projectile" or "incgrenade_projectile"
            or "molotov" or "weapon_molotov" or "incgrenade" or "weapon_incgrenade";

    // --- 接口实现 ---

    public string GetHelpEntry()
    {
        return $" {ChatColors.Green}/fh{ChatColors.Default} : 查看并设置 火疗/火焰伤害 模块";
    }

    public string GetStatusInfo()
    {
        if (!_settings.Enabled) return $"FireHeal: {ChatColors.Red}已禁用{ChatColors.Default}";
        string effect = _settings.Scale < 0 ? $"回血 {Math.Abs(_settings.Scale)}x" : (_settings.Scale == 0 ? "免疫" : $"受伤 {_settings.Scale}x");
        string cap = CaorenCupUtils.IsHpCapEnabled(_plugin) ? $" | /hpcap:{_plugin.Config.HpCap.Min}-{_plugin.Config.HpCap.Max}" : "";
        return $"FireHeal: {ChatColors.Green}启用{ChatColors.Default} | 目标:{_settings.Target.ToUpper()} | 效果:{effect}{cap}";
    }

    public string? GetPublicConfigInfo()
    {
        if (!_settings.Enabled) return null;
        string target = _settings.Target == "all" ? "全体玩家" : $"{_settings.Target.ToUpper()} 阵营";
        string effect = _settings.Scale < 0 ? $"恢复 {Math.Abs(_settings.Scale)} 倍生命" : (_settings.Scale == 0 ? "免疫伤害" : $"受到 {_settings.Scale} 倍伤害");
        return $"[踩火特效] {target} 在火焰中将会 {effect}。";
    }

    public string GetFeatureDescription()
    {
        return " [FireHeal] 站在燃烧弹/燃烧瓶的火焰中，根据设定的倍率修改受到的伤害。\n" +
               " 战术博弈功能：可以免疫火伤、双倍伤害、甚至是利用敌人的火来回血！";
    }
}
