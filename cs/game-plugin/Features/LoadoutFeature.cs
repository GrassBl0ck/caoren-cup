using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.Features;

public class LoadoutFeature : ICaorenFeature
{
    public string FeatureName => "Loadout (默认装备)";

    private const string Owner = "Loadout";
    private CaorenCupPlugin _plugin = null!;
    private bool _enabled;
    private bool Active => _enabled && _plugin.ManagedCvars.HasOwner(Owner);

    public void Init(CaorenCupPlugin plugin)
    {
        _plugin = plugin;
        plugin.AddCommand("css_health_shot", "发放医疗针：/health_shot（/hs） 对象 针型", OnHealthShot);
        plugin.AddCommand("css_hs", "发放医疗针：/hs 对象 heal/reg/imm/res", OnHealthShot);
        plugin.AddCommand("css_loadout", "默认装备控制: /loadout weapon|grenade|armor|buy|allow|healthshot|reset", OnCommand);
        plugin.AddCommand("loadout", "默认装备控制: /loadout weapon|grenade|armor|buy|allow|healthshot|reset", OnCommand);
    }

    public void OnConfigParsed(CaorenCupConfig config) { }

    public void OnUnload() => SetEnabled(false);

    public void SetEnabled(bool enabled)
    {
        if (!enabled)
        {
            _plugin.ManagedCvars.ResetOwner(Owner);
            _plugin.ClassicPresets.ClearShots();
        }
        _enabled = enabled;
    }

    public string GetHelpEntry() =>
        $" {ChatColors.Green}/loadout weapon|grenade|armor|buy|allow|healthshot|reset{ChatColors.Default} : 默认装备/武器池/治疗针";

    public string GetStatusInfo() =>
        $"Loadout: {(Active ? $"{ChatColors.Green}已启用" : $"{ChatColors.Red}已禁用")}{ChatColors.Default}";

    public string? GetPublicConfigInfo() => Active ? "[装备规则] 已修改默认武器/投掷物/护甲或购买规则。" : null;

    public string GetFeatureDescription() =>
        "Loadout 默认装备模块。\n" +
        "/loadout weapon <t/ct/all/0> <primary|secondary> <weapon|none>\n" +
        "/loadout grenade <t/ct/all/0> <grenade-list|none>\n" +
        "/loadout armor <all/0> <0|1|2>\n" +
        "/loadout buy <time> <anywhere 0/1>\n" +
        "/loadout allow <heavy> <pistols> <rifles> <smgs> <zeus>\n" +
        "/loadout healthshot <t/ct/all/0> <heal|regen|immune|resist>\n" +
        "/loadout reset 恢复本模块托管的 CVar。";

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

            ResetLoadout(player);
            return;
        }

        switch (action)
        {
            case "weapon":
                HandleWeapon(player, info);
                return;
            case "grenade":
                HandleGrenade(player, info);
                return;
            case "armor":
                HandleArmor(player, info);
                return;
            case "buy":
                HandleBuy(player, info);
                return;
            case "allow":
                HandleAllow(player, info);
                return;
            case "healthshot":
                HandleHealthshot(player, info);
                return;
            default:
                PrintUsage(player);
                return;
        }
    }

    private void ResetLoadout(CCSPlayerController? player)
    {
        if (RuleReset.Try(player, "/loadout", () => SetEnabled(false)))
            Announce("已请求恢复 /loadout 修改前的规则。");
    }

    private void HandleWeapon(CCSPlayerController? player, CommandInfo info)
    {
        if (info.ArgCount != 5)
        {
            PrintUsage(player);
            return;
        }

        string target = info.GetArg(2).Trim().ToLowerInvariant();
        string slot = info.GetArg(3).Trim().ToLowerInvariant();
        string weapon = NormalizeNone(info.GetArg(4).Trim());
        if (!(slot is "primary" or "secondary") || !IsEquipmentToken(weapon))
        {
            PrintUsage(player);
            return;
        }

        if (target == "0")
        {
            ResetLoadout(player);
            return;
        }

        if (!TryGetTeams(target, out bool t, out bool ct))
        {
            PrintUsage(player);
            return;
        }

        if (t) Set($"mp_t_default_{slot}", weapon, slot == "primary" ? "1" : "weapon_glock");
        if (ct) Set($"mp_ct_default_{slot}", weapon, slot == "primary" ? "1" : "weapon_usp_silencer");
        _enabled = true;
        Announce($"Loadout weapon {target} {slot} = {weapon}");
    }

    private void HandleGrenade(CCSPlayerController? player, CommandInfo info)
    {
        if (info.ArgCount < 4)
        {
            PrintUsage(player);
            return;
        }

        string target = info.GetArg(2).Trim().ToLowerInvariant();
        string grenades = NormalizeNone(string.Join(' ', Enumerable.Range(3, info.ArgCount - 3).Select(info.GetArg)).Trim());
        var tokens = grenades.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0 || !tokens.All(IsEquipmentToken))
        {
            PrintUsage(player);
            return;
        }

        if (target == "0")
        {
            ResetLoadout(player);
            return;
        }

        if (!TryGetTeams(target, out bool t, out bool ct))
        {
            PrintUsage(player);
            return;
        }

        if (t) Set("mp_t_default_grenades", grenades, "1");
        if (ct) Set("mp_ct_default_grenades", grenades, "1");
        _enabled = true;
        Announce($"Loadout grenade {target} = {grenades}");
    }

    private void HandleArmor(CCSPlayerController? player, CommandInfo info)
    {
        if (info.ArgCount != 4)
        {
            PrintUsage(player);
            return;
        }

        string target = info.GetArg(2).Trim().ToLowerInvariant();
        if (!(target is "all" or "0") || !int.TryParse(info.GetArg(3), out int armor) || armor is < 0 or > 2)
        {
            PrintUsage(player);
            return;
        }

        if (target == "0")
        {
            ResetLoadout(player);
            return;
        }

        Set("mp_free_armor", armor.ToString(), "0");
        _enabled = true;
        Announce($"Loadout armor all = {armor}");
    }

    private void HandleBuy(CCSPlayerController? player, CommandInfo info)
    {
        if (info.ArgCount != 4 || !CaorenCupUtils.TryParseFiniteFloat(info.GetArg(2), out float buyTime))
        {
            PrintUsage(player);
            return;
        }

        string anywhere = info.GetArg(3).Trim();
        if (anywhere != "0" && anywhere != "1")
        {
            PrintUsage(player);
            return;
        }

        Set("mp_buytime", buyTime.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture), "35");
        Set("mp_buy_anywhere", anywhere, "0");
        _enabled = true;
        Announce($"Loadout buy time={buyTime:0.###} anywhere={anywhere}");
    }

    private void HandleAllow(CCSPlayerController? player, CommandInfo info)
    {
        if (info.ArgCount != 7)
        {
            PrintUsage(player);
            return;
        }

        if (Enumerable.Range(2, 5).Any(index => !int.TryParse(info.GetArg(index), out _)))
        {
            PrintUsage(player);
            return;
        }

        Set("mp_weapons_allow_heavy", info.GetArg(2).Trim(), "-1");
        Set("mp_weapons_allow_pistols", info.GetArg(3).Trim(), "-1");
        Set("mp_weapons_allow_rifles", info.GetArg(4).Trim(), "-1");
        Set("mp_weapons_allow_smgs", info.GetArg(5).Trim(), "-1");
        Set("mp_weapons_allow_zeus", info.GetArg(6).Trim(), "5");
        _enabled = true;
        Announce($"Loadout allow heavy={info.GetArg(2)} pistols={info.GetArg(3)} rifles={info.GetArg(4)} smgs={info.GetArg(5)} zeus={info.GetArg(6)}");
    }

    private void HandleHealthshot(CCSPlayerController? player, CommandInfo info)
    {
        if (info.ArgCount != 4)
        {
            PrintUsage(player);
            return;
        }

        string target = info.GetArg(2).Trim().ToLowerInvariant();
        string mode = info.GetArg(3).Trim().ToLowerInvariant();
        if (mode is not ("heal" or "regen" or "immune" or "resist"))
        {
            PrintUsage(player);
            return;
        }

        if (target == "0")
        {
            ResetLoadout(player);
            return;
        }

        if (!ClassicTarget.TryGroup(target, out var group))
        {
            PrintUsage(player);
            return;
        }
        var kind = mode switch
        {
            "heal" => ClassicShotKind.Heal, "regen" => ClassicShotKind.Regen,
            "immune" => ClassicShotKind.Immune, _ => ClassicShotKind.Resist
        };
        _plugin.ClassicPresets.GiveShots(player, kind, group, target);
    }

    private void OnHealthShot(CCSPlayerController? player, CommandInfo info)
    {
        if (HasRoot(player)) _plugin.ClassicPresets.GiveShots(player, info);
    }

    private void Set(string name, string value, string fallbackDefault) =>
        _plugin.ManagedCvars.Set(Owner, name, value, fallbackDefault);

    private static string NormalizeNone(string value) =>
        value.Equals("none", StringComparison.OrdinalIgnoreCase) ? "1" : value;

    private static bool IsEquipmentToken(string token)
    {
        if (token is "0" or "1") return true;
        if (!token.StartsWith("weapon_", StringComparison.OrdinalIgnoreCase) &&
            !token.StartsWith("item_", StringComparison.OrdinalIgnoreCase)) return false;

        return token[^1] != '_' && token.All(character => char.IsAsciiLetterOrDigit(character) || character == '_');
    }

    private static bool TryGetTeams(string target, out bool t, out bool ct)
    {
        t = target is "t" or "all";
        ct = target is "ct" or "all";
        if (target == "0")
        {
            t = false;
            ct = false;
            return true;
        }
        return t || ct;
    }

    private static void PrintUsage(CCSPlayerController? player) =>
        CaorenCup.Contracts.CaorenCupCommandHelp.Reply(player, "/loadout");

    private bool HasRoot(CCSPlayerController? player)
    {
        if (player == null || AdminManager.PlayerHasPermissions(player, "@css/root")) return true;
        CaorenCupUtils.PrintToChat(player, "你没有权限使用此指令。");
        return false;
    }

    private static bool IsResetArg(string arg) => arg is "0" or "off" or "disable" or "reset";


    private static void Announce(string message) =>
        CaorenCupUtils.PrintToChatAll($"{ChatColors.Green}[Loadout]{ChatColors.Default} {message}");
}
