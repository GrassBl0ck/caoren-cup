using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaotaiCup.Features;

public class ModifierFeature : ICaorenFeature
{
    public string FeatureName => "Modifier (/combat 全局 CVar 规则)";

    private const string Owner = "Modifier";
    private CaotaiCupPlugin _plugin = null!;
    private bool _enabled;
    private bool Active => _enabled && _plugin.ManagedCvars.HasOwner(Owner);

    public void Init(CaotaiCupPlugin plugin)
    {
        _plugin = plugin;
        plugin.AddCommand("css_combat", "规则 CVar: /combat hit-scale|headshot|vampire|selfdamage|he-damage|reset", OnCommand);
        plugin.AddCommand("combat", "规则 CVar: /combat hit-scale|headshot|vampire|selfdamage|he-damage|reset", OnCommand);
    }

    public void OnConfigParsed(CaotaiCupConfig config) { }

    public void OnUnload() => SetEnabled(false);

    public void SetEnabled(bool enabled)
    {
        if (!enabled) _plugin.ManagedCvars.ResetOwner(Owner);
        _enabled = enabled;
    }

    public string GetHelpEntry() =>
        $" {ChatColors.Green}/combat hit-scale|headshot|vampire|selfdamage|he-damage|reset{ChatColors.Default} : 爆头/吸血/自伤/高爆 CVar";

    public string GetStatusInfo() =>
        $"Modifier: {(Active ? $"{ChatColors.Green}已启用" : $"{ChatColors.Red}已禁用")}{ChatColors.Default}";

    public string? GetPublicConfigInfo() =>
        Active ? "[全局 CVar 规则] 已修改命中部位、爆头限定、吸血、自伤或高爆伤害。" : null;

    public string GetFeatureDescription() =>
        "/combat hit-scale <t/ct/all/0> <headScale> <bodyScale>  (命中部位 CVar)\n" +
        "/combat headshot <0/1>  (全局)\n" +
        "/combat vampire <amount>  (全局)\n" +
        "/combat selfdamage <amount>  (全局)\n" +
        "/combat he-damage <scale>  (全局，只改高爆伤害倍率)\n" +
        "/combat reset 恢复本模块托管的 CVar。\n" +
        "普通受伤倍率/锁血请用 /dmg，持续扣血请用 /bleed，火焰伤害请用 /fh。";

    private void OnCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (!HasRoot(player)) return;

        if (info.ArgCount < 2)
        {
            PrintUsage(player);
            return;
        }

        string action = info.GetArg(1).Trim().ToLowerInvariant();
        if (IsResetArg(action))
        {
            if (info.ArgCount != 2)
            {
                PrintUsage(player);
                return;
            }

            if (RuleReset.Try(player, "/combat", () => SetEnabled(false)))
                Announce("已请求恢复 /combat 修改前的规则。");
            return;
        }

        switch (action)
        {
            case "hit-scale":
            case "hitscale":
                HandleHitScale(player, info);
                return;
            case "damage":
                Reply(player, "/combat damage 已停用，避免和 /dmg 重叠。命中部位倍率请用 /combat hit-scale，普通受伤倍率请用 /dmg。");
                return;
            case "headshot":
                HandleSingle(player, info, "mp_damage_headshot_only", "false", isToggle: true);
                return;
            case "vampire":
                HandleSingle(player, info, "mp_damage_vampiric_amount", "0");
                return;
            case "drain":
                Reply(player, "/combat drain 已停用，避免和 /bleed 重叠。请使用 /bleed <t/ct/all/0> <秒> <负数扣血>。");
                return;
            case "selfdamage":
                HandleSingle(player, info, "mp_weapon_self_inflict_amount", "0");
                return;
            case "he-damage":
            case "hedamage":
                HandleHeDamage(player, info);
                return;
            case "grenade-damage":
                HandleLegacyGrenadeDamage(player, info);
                return;
            default:
                PrintUsage(player);
                return;
        }
    }

    private void HandleHitScale(CCSPlayerController? player, CommandInfo info)
    {
        if (info.ArgCount != 5 || !TryParseFloat(info.GetArg(3), out float head) || !TryParseFloat(info.GetArg(4), out float body))
        {
            PrintUsage(player);
            return;
        }

        string target = info.GetArg(2).Trim().ToLowerInvariant();
        if (target == "0")
        {
            if (RuleReset.Try(player, "/combat", () => SetEnabled(false)))
                Announce("已请求恢复 /combat 修改前的规则。");
            return;
        }

        if (!TryGetTeams(target, out bool t, out bool ct))
        {
            PrintUsage(player);
            return;
        }

        if (t)
        {
            Set("mp_damage_scale_t_head", Format(head), "1");
            Set("mp_damage_scale_t_body", Format(body), "1");
        }

        if (ct)
        {
            Set("mp_damage_scale_ct_head", Format(head), "1");
            Set("mp_damage_scale_ct_body", Format(body), "1");
        }

        _enabled = true;
        Announce($"hit-scale {target} head={head:0.###} body={body:0.###}");
    }

    private void HandleSingle(CCSPlayerController? player, CommandInfo info, string cvar, string fallback, bool isToggle = false)
    {
        if (info.ArgCount != 3)
        {
            PrintUsage(player);
            return;
        }

        string value = info.GetArg(2).Trim();
        bool valid = isToggle
            ? value is "0" or "1" || bool.TryParse(value, out _)
            : TryParseFloat(value, out _);
        if (!valid)
        {
            PrintUsage(player);
            return;
        }

        Set(cvar, value, fallback);
        _enabled = true;
        Announce($"{cvar} = {value}");
    }

    private void HandleHeDamage(CCSPlayerController? player, CommandInfo info)
    {
        if (info.ArgCount != 3 || !TryParseFloat(info.GetArg(2), out float he))
        {
            PrintUsage(player);
            return;
        }

        Set("sv_hegrenade_damage_multiplier", Format(he), "1");
        _enabled = true;
        Announce($"HE damage scale = {he:0.###}");
    }

    private void HandleLegacyGrenadeDamage(CCSPlayerController? player, CommandInfo info)
    {
        if (info.ArgCount is < 3 or > 4 || !TryParseFloat(info.GetArg(2), out float he) ||
            (info.ArgCount == 4 && !TryParseFloat(info.GetArg(3), out _)))
        {
            PrintUsage(player);
            return;
        }

        Set("sv_hegrenade_damage_multiplier", Format(he), "1");
        _enabled = true;
        Reply(player, "已只应用 HE 伤害倍率；火焰伤害请使用 /fh，避免与 FireHeal 模块重叠。");
        Announce($"HE damage scale = {he:0.###}");
    }

    private void Set(string name, string value, string fallbackDefault) =>
        _plugin.ManagedCvars.Set(Owner, name, value, fallbackDefault);

    private static bool TryGetTeams(string target, out bool t, out bool ct)
    {
        t = target is "t" or "all";
        ct = target is "ct" or "all";
        return t || ct;
    }

    private static bool TryParseFloat(string value, out float result) =>
        float.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out result)
        && float.IsFinite(result);

    private static string Format(float value) => value.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    private static bool IsResetArg(string arg) => arg is "0" or "off" or "disable" or "reset";

    private static void PrintUsage(CCSPlayerController? player) =>
        CaotaiCup.Contracts.CaotaiCupCommandHelp.Reply(player, "/combat");

    private bool HasRoot(CCSPlayerController? player)
    {
        if (player == null || AdminManager.PlayerHasPermissions(player, "@css/root")) return true;
        CaotaiCupUtils.PrintToChat(player, "你没有权限使用此指令。");
        return false;
    }

    private static void Reply(CCSPlayerController? player, string message)
    {
        if (player == null) CaotaiCup.Contracts.CaotaiCupChat.PrintToConsole($"[Mod] {message}");
        else CaotaiCupUtils.PrintToChat(player, message);
    }

    private static void Announce(string message) =>
        CaotaiCupUtils.PrintToChatAll($"{ChatColors.Green}[Mod]{ChatColors.Default} {message}");
}
