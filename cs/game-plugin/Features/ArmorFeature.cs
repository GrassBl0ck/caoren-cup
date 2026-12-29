using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Utils;
using System;

namespace CaorenCup.Features;

public partial class ArmorFeature : ICaorenFeature
{
    public string FeatureName => "Armor (防弹衣耐久控制)";

    private CaorenCupPlugin _plugin = null!;

    // 独立运行时配置：不写入 CaorenCup.json，重启后默认关闭
    private ArmorRuntimeSettings _settings = new();

    private sealed class ArmorRuntimeSettings
    {
        public bool Enabled { get; set; } = false;
        public string Target { get; set; } = "all"; // t, ct, all
        public int Value { get; set; } = 100;
    }

    private int _revision;

    public void Init(CaorenCupPlugin plugin)
    {
        _plugin = plugin;
        plugin.RegisterListener<Listeners.OnMapEnd>(() => _revision++);
        plugin.RegisterEventHandler<EventRoundStart>((_, _) =>
        {
            _revision++;
            return HookResult.Continue;
        });

        // /armor 会走 css_armor；额外注册 armor 是为了兼容控制台直接输入 armor
        plugin.AddCommand("css_armor", "设置购买防弹衣后的耐久: /armor <t/ct/all/0> <Value>", OnArmorCommand);
        plugin.AddCommand("armor", "设置购买防弹衣后的耐久: /armor <t/ct/all/0> <Value>", OnArmorCommand);

        // 必须用 Post：等游戏先完成购买、先把护甲设成默认 100，再由本模块覆盖成自定义值
        plugin.RegisterEventHandler<EventItemPurchase>(OnItemPurchase, HookMode.Post);
    }

    public void OnConfigParsed(CaorenCupConfig config)
    {
        // 独立版不依赖总配置
    }

    public void OnUnload()
    {
        // 不修改现有玩家护甲，只停止后续干预
        SetEnabled(false);
    }

    public void SetEnabled(bool enabled)
    {
        _revision++;
        _settings.Enabled = enabled;
    }

    private void OnArmorCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (player != null && !AdminManager.PlayerHasPermissions(player, "@css/root"))
        {
            CaorenCupUtils.PrintToChat(player, "你没有权限使用此指令。");
            return;
        }

        if (info.ArgCount == 1)
        {
            PrintUsage(player);
            return;
        }

        string targetArg = info.GetArg(1).Trim().ToLowerInvariant();

        if (targetArg == "0" || targetArg == "off" || targetArg == "disable")
        {
            if (info.ArgCount != 2)
            {
                PrintUsage(player);
                return;
            }

            _plugin.TakeOverTemporary("armor");
            SetEnabled(false);
            CaorenCupUtils.PrintToChatAll($"{ChatColors.Green}Armor 防弹衣耐久控制{ChatColors.Default} 已禁用，后续购买防弹衣恢复游戏默认耐久。");
            return;
        }

        if (targetArg != "t" && targetArg != "ct" && targetArg != "all")
        {
            PrintUsage(player);
            return;
        }

        if (info.ArgCount != 3)
        {
            PrintUsage(player);
            return;
        }

        if (!CaorenCupUtils.TryParseOptionalInt(info.GetArg(2), _settings.Value, out int armorValue))
        {
            PrintUsage(player);
            return;
        }

        // 允许 0，表示买了防弹衣也变成 0 护甲。
        // 上限给到 1000，避免误输入特别大的数把属性写爆。
        int clampedValue = Math.Clamp(armorValue, 0, 1000);

        _plugin.TakeOverTemporary("armor");
        SetEnabled(true);
        _settings.Target = targetArg;
        _settings.Value = clampedValue;

        string targetName = GetTargetDisplayName(targetArg);

        CaorenCupUtils.PrintToChatAll(
            $"{ChatColors.Green}Armor 防弹衣耐久控制已启用！{ChatColors.Default} " +
            $"目标:{ChatColors.Green}{targetName}{ChatColors.Default} | " +
            $"购买防弹衣后耐久:{ChatColors.Green}{clampedValue}{ChatColors.Default}"
        );

        if (armorValue != clampedValue)
        {
            Reply(player, $"输入值 {armorValue} 已被限制为 {clampedValue}。");
        }
    }

    private static void PrintUsage(CCSPlayerController? player) =>
        CaorenCup.Contracts.CaorenCupCommandHelp.Reply(player, "/armor");

    private HookResult OnItemPurchase(EventItemPurchase @event, GameEventInfo info)
    {
        if (!_settings.Enabled) return HookResult.Continue;

        var player = @event.Userid;
        if (player == null || !player.IsValid || player.IsBot) return HookResult.Continue;
        if (!player.PawnIsAlive) return HookResult.Continue;

        if (!IsTarget(player)) return HookResult.Continue;

        string weapon = (@event.Weapon ?? string.Empty).Trim().ToLowerInvariant();
        if (!IsArmorPurchase(weapon)) return HookResult.Continue;

        // 多延迟几次是为了防止购买事件后游戏本身又把 ArmorValue 覆盖回 100。
        int revision = _revision;
        var settings = _settings;
        uint life = player.PlayerPawn.Raw;
        byte team = player.TeamNum;
        void Reapply()
        {
            if (revision != _revision || !ReferenceEquals(settings, _settings) || !settings.Enabled ||
                !player.IsValid || !player.PawnIsAlive || player.TeamNum != team || player.PlayerPawn.Raw != life)
                return;

            // 只纠正引擎回写的默认满甲，不抹掉购买后已受到的伤害。
            if (player.PlayerPawn.Value is { IsValid: true, ArmorValue: 100 })
                ApplyArmor(player);
        }
        ApplyArmor(player);
        _plugin.AddTimer(0.05f, Reapply);
        _plugin.AddTimer(0.20f, Reapply);

        return HookResult.Continue;
    }

    private bool IsArmorPurchase(string weapon)
    {
        // 常见事件值：
        // item_kevlar       = 防弹衣
        // item_assaultsuit  = 防弹衣 + 头盔
        // 不处理 item_helmet，因为它只买头盔，不应强行改护甲耐久。
        if (weapon == "item_kevlar" || weapon == "kevlar") return true;
        if (weapon == "item_assaultsuit" || weapon == "assaultsuit") return true;

        // 兼容不同版本事件名
        if (weapon.Contains("kevlar")) return true;
        if (weapon.Contains("assaultsuit")) return true;
        if (weapon.Contains("vest")) return true;

        return false;
    }

    private void ApplyArmor(CCSPlayerController player)
    {
        if (player == null || !player.IsValid || !player.PawnIsAlive) return;

        var pawn = player.PlayerPawn.Value;
        if (pawn == null || !pawn.IsValid) return;

        if (_leasedArmor != null) _leasedArmor.TryAdd(pawn.EntityHandle.Raw, (pawn.ArmorValue,_settings.Value));
        pawn.ArmorValue = _settings.Value;

        // 尽量同步到客户端 HUD。不同 CSS 版本 schema 名可能不同，所以做容错。
        try
        {
            Utilities.SetStateChanged(pawn, "CCSPlayerPawn", "m_ArmorValue");
        }
        catch
        {
            try
            {
                Utilities.SetStateChanged(pawn, "CCSPlayerPawnBase", "m_ArmorValue");
            }
            catch
            {
                // 某些版本不需要手动 SetStateChanged，直接写 ArmorValue 也会生效。
            }
        }
    }

    private bool IsTarget(CCSPlayerController player)
    {
        if (_settings.Target == "all") return true;

        if (_settings.Target == "t" &&
            player.TeamNum == (byte)CsTeam.Terrorist)
            return true;

        if (_settings.Target == "ct" &&
            player.TeamNum == (byte)CsTeam.CounterTerrorist)
            return true;

        return false;
    }

    private string GetTargetDisplayName(string target)
    {
        return target switch
        {
            "t" => "T方",
            "ct" => "CT方",
            "all" => "全体玩家",
            _ => target.ToUpperInvariant()
        };
    }

    private void Reply(CCSPlayerController? player, string message)
    {
        if (player != null && player.IsValid)
            CaorenCupUtils.PrintToChat(player, message);
        else
            CaorenCup.Contracts.CaorenCupChat.PrintToConsole(message);
    }

    public string GetHelpEntry()
    {
        return $" {ChatColors.Green}/armor{ChatColors.Default} : 设置购买防弹衣后的护甲耐久";
    }

    public string GetStatusInfo()
    {
        if (!_settings.Enabled)
            return $"Armor: {ChatColors.Red}已禁用{ChatColors.Default}";

        return $"Armor: {ChatColors.Green}已启用{ChatColors.Default} | 目标:{_settings.Target.ToUpper()} | 买甲后护甲:{_settings.Value}";
    }

    public string? GetPublicConfigInfo()
    {
        if (!_settings.Enabled) return null;
        return $"[防弹衣耐久] {GetTargetDisplayName(_settings.Target)}购买防弹衣后护甲耐久 = {_settings.Value}";
    }

    public string GetFeatureDescription()
    {
        return " [Armor] 防弹衣耐久控制模块。\n" +
               " 管理员可用 /armor <t/ct/all/0> <Value> 控制某一方购买防弹衣后的护甲耐久。\n" +
               " 例如 /armor t 50 表示 T 方购买防弹衣后护甲耐久固定为 50。\n" +
               " 例如 /armor ct 150 表示 CT 方购买防弹衣后护甲耐久固定为 150。\n" +
               " /armor 0 可关闭模块，关闭后恢复游戏默认买甲逻辑。";
    }
}
