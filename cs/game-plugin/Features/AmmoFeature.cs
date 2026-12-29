using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Utils;
using System;

namespace CaorenCup.Features;

public class AmmoFeature : ICaorenFeature
{
    public string FeatureName => "无中生有(弹药/道具概率保留)模块";

    private CaorenCupPlugin _plugin = null!;
    private CaorenCupConfig _config = null!;
    private readonly Random _rnd = new Random();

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

        // 监听开火事件 (处理枪械子弹)
        _plugin.RegisterEventHandler<EventWeaponFire>(OnWeaponFire, HookMode.Post);

        // 监听投掷物扔出事件 (处理道具保留)
        _plugin.RegisterEventHandler<EventGrenadeThrown>(OnGrenadeThrown, HookMode.Post);

        _plugin.AddCommand("css_ammo", "控制弹药与道具的消耗概率", OnAmmoCommand);
    }

    public void OnConfigParsed(CaorenCupConfig config)
    {
        _revision++;
        _config = config;
    }

    public void OnUnload() => _revision++;

    public void SetEnabled(bool enabled)
    {
        _revision++;
        _config.Ammo.Enabled = enabled;
        _plugin.SaveConfig();
    }

    // --- 集成指令处理器 ---
    private void OnAmmoCommand(CCSPlayerController? player, CommandInfo info)
    {
        int argCount = info.ArgCount;
        string targetArg = argCount >= 2 ? info.GetArg(1).ToLowerInvariant() : "";
        bool stop = argCount == 2 && targetArg == "0";
        float bulletProb = _config.Ammo.BulletChance;
        float nadeProb = _config.Ammo.GrenadeChance;
        if (!stop && (argCount < 2 || argCount > 4 || targetArg is not ("t" or "ct" or "all")
            || (argCount >= 3 && (!float.TryParse(info.GetArg(2), out bulletProb) || !float.IsFinite(bulletProb)))
            || (argCount >= 4 && (!float.TryParse(info.GetArg(3), out nadeProb) || !float.IsFinite(nadeProb)))))
        {
            CaorenCup.Contracts.CaorenCupCommandHelp.Reply(player, "/ammo");
            CaorenCup.Contracts.CaorenCupCommandHelp.ReplyLine(player, $"当前状态：{GetStatusInfo()}");
            return;
        }
        if (player != null && !AdminManager.PlayerHasPermissions(player, "@css/root"))
        {
            CaorenCupUtils.PrintToChat(player, "无权限执行此指令。");
            return;
        }
        if (stop)
        {
            _plugin.TakeOverTemporary("ammo");
            SetEnabled(false);
            string msg = "已 \u0002禁用\u0001 无中生有(弹药)模块。";
            CaorenCupUtils.PrintToChatAll(msg);
            return;
        }

        // 限制在 0-100 之间
        bulletProb = Math.Clamp(bulletProb, 0f, 100f);
        nadeProb = Math.Clamp(nadeProb, 0f, 100f);

        _plugin.TakeOverTemporary("ammo");
        _revision++;
        _config.Ammo.Enabled = true;
        _config.Ammo.Target = targetArg;
        _config.Ammo.BulletChance = bulletProb;
        _config.Ammo.GrenadeChance = nadeProb;
        _plugin.SaveConfig();

        string msgAll = $"弹药规则已改变 -> 阵营: \u0004{targetArg.ToUpper()}\u0001 | 不耗弹: \u0004{bulletProb}%\u0001 | 不耗雷: \u0004{nadeProb}%\u0001";
        CaorenCupUtils.PrintToChatAll(msgAll);
    }

    // --- 核心逻辑 1：枪械子弹返还与 UI 同步 ---
    private HookResult OnWeaponFire(EventWeaponFire @event, GameEventInfo info)
    {
        if (!_config.Ammo.Enabled || _config.Ammo.BulletChance <= 0) return HookResult.Continue;

        var player = @event.Userid;
        if (player == null || !player.IsValid || !player.PawnIsAlive) return HookResult.Continue;
        if (CaorenCup.Contracts.CaorenCupPlayerEffectsAccess.Get(player) is not null) return HookResult.Continue;

        // 检查阵营
        bool isMatch = _config.Ammo.Target == "all" ||
                      (_config.Ammo.Target == "t" && player.TeamNum == (byte)CsTeam.Terrorist) ||
                      (_config.Ammo.Target == "ct" && player.TeamNum == (byte)CsTeam.CounterTerrorist);

        if (!isMatch) return HookResult.Continue;

        // 排除非枪械武器 (刀、电击枪、手雷等)
        string weaponName = @event.Weapon;
        if (weaponName.Contains("knife") || weaponName.Contains("bayonet") ||
            weaponName.Contains("grenade") || weaponName.Contains("flashbang") ||
            weaponName.Contains("molotov") || weaponName.Contains("decoy") || weaponName.Contains("taser"))
        {
            return HookResult.Continue;
        }

        // RNG 掷骰子判定 (生成 0~100 的随机数)
        if (_rnd.NextDouble() * 100.0 <= _config.Ammo.BulletChance)
        {
            var pawn = player.PlayerPawn.Value;
            var activeWeapon = pawn?.WeaponServices?.ActiveWeapon.Value;

            if (activeWeapon != null && activeWeapon.IsValid)
            {
                // CS2 引擎已经在开火时扣除了 1 发子弹，我们在此刻给它加回来
                CaorenCup.Contracts.CaorenCupWeaponAmmo.AddClip(activeWeapon, 1);
            }
        }

        return HookResult.Continue;
    }

    // --- 核心逻辑 2：道具扔出后重新发放 ---
    private HookResult OnGrenadeThrown(EventGrenadeThrown @event, GameEventInfo info)
    {
        if (!_config.Ammo.Enabled || _config.Ammo.GrenadeChance <= 0) return HookResult.Continue;

        var player = @event.Userid;
        if (player == null || !player.IsValid || !player.PawnIsAlive) return HookResult.Continue;
        if (CaorenCup.Contracts.CaorenCupPlayerEffectsAccess.Get(player) is not null) return HookResult.Continue;

        bool isMatch = _config.Ammo.Target == "all" ||
                      (_config.Ammo.Target == "t" && player.TeamNum == (byte)CsTeam.Terrorist) ||
                      (_config.Ammo.Target == "ct" && player.TeamNum == (byte)CsTeam.CounterTerrorist);

        if (!isMatch) return HookResult.Continue;

        // RNG 掷骰子
        if (_rnd.NextDouble() * 100.0 <= _config.Ammo.GrenadeChance)
        {
            string thrownWeapon = @event.Weapon;
            // 补齐前缀 (例如 "hegrenade" 转换为 "weapon_hegrenade")
            if (!thrownWeapon.StartsWith("weapon_"))
            {
                thrownWeapon = "weapon_" + thrownWeapon;
            }

            // 【核心防打断机制】
            // 如果在道具刚离手的瞬间立刻发武器，会强制打断玩家的投掷后摇手部动作。
            // 延迟 0.1 秒发枪是最佳的平滑过渡方案，UI会像魔术一样重新刷出一个雷。
            int revision = _revision;
            uint controller = player.EntityHandle.Raw;
            uint life = player.PlayerPawn.Raw;
            byte team = player.TeamNum;
            _plugin.AddTimer(0.1f, () =>
            {
                if (revision == _revision && _config.Ammo.Enabled && player.IsValid &&
                    player.EntityHandle.Raw == controller && player.TeamNum == team &&
                    player.PawnIsAlive && player.PlayerPawn.Raw == life &&
                    CaorenCup.Contracts.CaorenCupPlayerEffectsAccess.Get(player) is null)
                {
                    CaorenCup.Contracts.CaorenCupGrenadeSupply.TryGive(player, thrownWeapon);
                }
            });
        }

        return HookResult.Continue;
    }

    // --- 接口信息实现 ---
    public string GetHelpEntry() => "/ammo - 无中生有(弹药/道具概率保留)控制";

    public string GetStatusInfo() => _config.Ammo.Enabled ? $"已开启 (阵营:{_config.Ammo.Target.ToUpper()} 不耗弹:{_config.Ammo.BulletChance}% 不耗雷:{_config.Ammo.GrenadeChance}%)" : "已禁用";

    public string? GetPublicConfigInfo() => _config.Ammo.Enabled ? $"无中生有: \u0004{_config.Ammo.Target.ToUpper()}\u0001 阵营部分弹药不消耗" : null;

    public string GetFeatureDescription()
    {
        if (!_config.Ammo.Enabled)
            return "物资配给目前一切正常。";

        string target = _config.Ammo.Target.ToUpper() == "ALL" ? "所有" : _config.Ammo.Target.ToUpper();

        return $"【无中生有】{target} 阵营的玩家在扣动扳机时，有概率不消耗任何子弹；扔出道具时，也有概率不消耗。";
    }
}
