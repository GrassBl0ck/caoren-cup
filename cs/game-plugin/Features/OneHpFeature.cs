using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Admin;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Utils;
using System;
using System.Collections.Generic;
using System.Linq;

namespace CaotaiCup.Features;

public partial class OneHpFeature : ICaorenFeature
{
    public string FeatureName => "秽土转生/亡语模块";

    private CaotaiCupPlugin _plugin = null!;
    private CaotaiCupConfig _config = null!;

    // 追踪每回合触发过的玩家
    private readonly HashSet<uint> _triggeredPlayers = new HashSet<uint>();

    // 追踪锁血无敌名单
    private sealed record HpLock(uint Life, int Health, int Epoch);
    private readonly Dictionary<uint, HpLock> _lockedHpPlayers = new();

    // 追踪回合状态，防止回合结束后还强制复活人
    private bool _isRoundActive = false;

    public void Init(CaotaiCupPlugin plugin)
    {
        _plugin = plugin;

        _plugin.RegisterListener<Listeners.OnMapEnd>(OnUnload);
        _plugin.RegisterEventHandler<EventPlayerSpawn>((evt, _) =>
        {
            if (evt.Userid is { IsValid: true } player)
                _lockedHpPlayers.Remove(player.EntityHandle.Raw);
            return HookResult.Continue;
        });
        _plugin.RegisterEventHandler<EventRoundStart>(OnRoundStart);
        _plugin.RegisterEventHandler<EventRoundEnd>(OnRoundEnd);
        _plugin.RegisterEventHandler<EventPlayerDeath>(OnPlayerDeath, HookMode.Pre);
        _plugin.RegisterEventHandler<EventPlayerHurt>(OnPlayerHurt, HookMode.Post);

        _plugin.AddCommand("css_1hp", "控制秽土转生与亡语效果", OnOneHpCommand);
    }

    public void OnConfigParsed(CaotaiCupConfig config)
    {
        CancelPending();
        _config = config;
    }

    public void OnUnload()
    {
        _isRoundActive = false;
        _triggeredPlayers.Clear();
        CancelPending();
    }

    private void CancelPending()
    {
        _lifeEpoch++;
        _lockedHpPlayers.Clear();
    }

    public void SetEnabled(bool enabled)
    {
        if (!enabled) CancelPending();
        _config.OneHp.Enabled = enabled;
        _plugin.SaveConfig();
    }

    // --- 回合生命周期 ---
    private HookResult OnRoundStart(EventRoundStart @event, GameEventInfo info)
    {
        _triggeredPlayers.Clear();
        CancelPending();
        _isRoundActive = true;
        return HookResult.Continue;
    }

    private HookResult OnRoundEnd(EventRoundEnd @event, GameEventInfo info)
    {
        OnUnload();
        return HookResult.Continue;
    }

    // --- 集成指令处理器 ---
    private void OnOneHpCommand(CCSPlayerController? player, CommandInfo info)
    {
        if (player != null && !AdminManager.PlayerHasPermissions(player, "@css/root"))
        {
            CaotaiCupUtils.PrintToChat(player, "无权限执行此指令。");
            return;
        }

        int argCount = info.ArgCount;

        if (argCount == 1)
        {
            PrintUsage(player);
            return;
        }

        if (argCount > 7)
        {
            PrintUsage(player);
            return;
        }

        string targetArg = info.GetArg(1).ToLower();

        if (targetArg == "0")
        {
            if (argCount != 2)
            {
                PrintUsage(player);
                return;
            }

            _plugin.TakeOverTemporary("revive");
            _plugin.TakeOverTemporary("death");
            SetEnabled(false);
            string msg = "已 \u0002禁用\u0001 秽土转生模块。";
            CaotaiCupUtils.PrintToChatAll(msg);
            return;
        }

        if (targetArg != "t" && targetArg != "ct" && targetArg != "all")
        {
            PrintUsage(player);
            return;
        }

        if (argCount < 3 || !CaotaiCupUtils.TryParseOptionalInt(info.GetArg(2), _config.OneHp.Mode, out int mode) || mode < 1 || mode > 2)
        {
            PrintUsage(player);
            return;
        }

        float arg1 = _config.OneHp.Arg1;
        float arg2 = _config.OneHp.Arg2;
        float arg3 = _config.OneHp.Arg3;
        float arg4 = _config.OneHp.Arg4;

        if ((argCount >= 4 && !CaotaiCupUtils.TryParseOptionalFloat(info.GetArg(3), arg1, out arg1)) ||
            (argCount >= 5 && !CaotaiCupUtils.TryParseOptionalFloat(info.GetArg(4), arg2, out arg2)) ||
            (argCount >= 6 && !CaotaiCupUtils.TryParseOptionalFloat(info.GetArg(5), arg3, out arg3)) ||
            (argCount >= 7 && !CaotaiCupUtils.TryParseOptionalFloat(info.GetArg(6), arg4, out arg4)))
        {
            PrintUsage(player);
            return;
        }

        // Omitted parameters retain the previous values, which may belong to the other mode.
        if (mode == 1 && arg1 is not (0f or 1f or 2f))
        {
            CaotaiCup.Contracts.CaotaiCupChat.Reply(player, "请指定复活位置：0 原地、1 己方出生点、2 敌方出生点。");
            return;
        }
        if (arg1 < 0 || arg2 < 0 || (mode == 1 && (arg3 < 1 || arg4 < 0)))
        {
            CaotaiCup.Contracts.CaotaiCupChat.Reply(player, mode == 1
                ? "复活血量至少为 1，等待时间和无敌时间不能为负数。"
                : "爆炸伤害和半径不能为负数。");
            return;
        }

        _plugin.TakeOverTemporary("revive");
        _plugin.TakeOverTemporary("death");
        var previous = _config.OneHp;
        if (!previous.Enabled || previous.Target != targetArg || previous.Mode != mode ||
            previous.Arg1 != arg1 || previous.Arg2 != arg2 || previous.Arg3 != arg3 || previous.Arg4 != arg4)
            CancelPending();
        _config.OneHp.Enabled = true;
        _config.OneHp.Target = targetArg;
        _config.OneHp.Mode = mode;
        _config.OneHp.Arg1 = arg1;
        _config.OneHp.Arg2 = arg2;
        _config.OneHp.Arg3 = arg3;
        _config.OneHp.Arg4 = arg4;
        _plugin.SaveConfig();

        string modeStr = mode == 1 ? "秽土转生" : "死后自爆";
        CaotaiCupUtils.PrintToChatAll($"效果已更新 -> 阵营: \u0004{targetArg.ToUpper()}\u0001 | 模式: \u0004{modeStr}\u0001");
    }

    private static void PrintUsage(CCSPlayerController? player) =>
        CaotaiCup.Contracts.CaotaiCupCommandHelp.Reply(player, "/1hp");

    // --- 锁血机制 ---
    private HookResult OnPlayerHurt(EventPlayerHurt @event, GameEventInfo info)
    {
        if (!_config.OneHp.Enabled) return HookResult.Continue;

        var victim = @event.Userid;
        if (victim == null || !victim.IsValid) return HookResult.Continue;

        if (_lockedHpPlayers.TryGetValue(victim.EntityHandle.Raw, out var protection) &&
            protection.Epoch == _lifeEpoch && protection.Life == victim.PlayerPawn.Raw)
        {
            var pawn = victim.PlayerPawn?.Value;
            if (pawn != null && victim.PawnIsAlive)
            {
                CaotaiCupUtils.ApplyModuleSetHealth(_plugin, pawn, protection.Health);
            }
        }
        return HookResult.Continue;
    }

    // --- 核心事件逻辑 ---
    internal void ResetChaosLife(CCSPlayerController player) => _triggeredPlayers.Remove(player.EntityHandle.Raw);

    private HookResult OnPlayerDeath(EventPlayerDeath @event, GameEventInfo info)
    {
        if (!_config.OneHp.Enabled || !_isRoundActive) return HookResult.Continue;

        var player = @event.Userid;
        if (player == null || !player.IsValid) return HookResult.Continue;

        if (_triggeredPlayers.Contains(player.EntityHandle.Raw)) return HookResult.Continue;

        bool isMatch = _config.OneHp.Target == "all" ||
                      (_config.OneHp.Target == "t" && player.TeamNum == (byte)CsTeam.Terrorist) ||
                      (_config.OneHp.Target == "ct" && player.TeamNum == (byte)CsTeam.CounterTerrorist);

        if (!isMatch) return HookResult.Continue;

        int mode = _config.OneHp.Mode;

        if (mode == 1) // 模式1：秽土转生
        {
            // 判定是否是全队最后一人，最后一人不能复活，否则回合直接就输了
            int aliveCount = Utilities.GetPlayers().Count(p =>
                p != null && p.IsValid && p.TeamNum == player.TeamNum && p.PawnIsAlive && p.Index != player.Index);

            if (aliveCount > 0)
            {
                ExecuteResurrection(player, (int)_config.OneHp.Arg1, _config.OneHp.Arg2, (int)_config.OneHp.Arg3, _config.OneHp.Arg4);
                _triggeredPlayers.Add(player.EntityHandle.Raw);
            }
        }
        else if (mode == 2) // 模式2：正常死，自爆
        {
            _triggeredPlayers.Add(player.EntityHandle.Raw);
            ExecuteExplosion(player, (int)_config.OneHp.Arg1, _config.OneHp.Arg2);
        }

        return HookResult.Continue;
    }

    // --- 秽土转生与神装发放逻辑 ---
    private void ExecuteResurrection(CCSPlayerController player, int locationType, float delay, int targetHp, float invincibilityTime)
    {
        var pawn = player.PlayerPawn.Value;
        if (pawn == null) return;

        // 提前预存目标坐标 (默认 null 代表使用自带出生点)
        Vector? targetPos = null;
        QAngle? targetAng = null;

        CBaseEntity? location = locationType == 0 ? pawn : null;
        if (locationType == 2)
        {
            string type = player.TeamNum == (byte)CsTeam.CounterTerrorist
                ? "info_player_terrorist" : "info_player_counterterrorist";
            var spawns = Utilities.FindAllEntitiesByDesignerName<CBaseEntity>(type)
                .Where(spawn => spawn is { IsValid: true, AbsOrigin: not null, AbsRotation: not null }).ToList();
            if (spawns.Count > 0) location = spawns[Random.Shared.Next(spawns.Count)];
        }
        if (location is { IsValid: true, AbsOrigin: { } origin, AbsRotation: { } angle })
        {
            targetPos = new Vector(origin.X, origin.Y, origin.Z);
            targetAng = new QAngle(angle.X, angle.Y, angle.Z);
        }

        int epoch = _lifeEpoch;
        uint controller = player.EntityHandle.Raw;
        byte team = player.TeamNum;
        uint deadLife = player.PlayerPawn.Raw;
        CCSPlayerController? Current(uint life, bool alive)
        {
            if (!_isRoundActive || epoch != _lifeEpoch || !_config.OneHp.Enabled || _config.OneHp.Mode != 1)
                return null;
            var current = new CHandle<CCSPlayerController>(controller).Value;
            return current is { IsValid: true, Connected: PlayerConnectedState.Connected } &&
                   current.TeamNum == team && current.PlayerPawn.Raw == life && current.PawnIsAlive == alive
                ? current : null;
        }
        var visuals = _plugin.Visuals;
        var waiting = visuals?.Start("revive", player, "wait", Server.CurrentTime + delay);
        // 开始倒计时转生
        _plugin.AddTimer(delay, () =>
        {
            visuals?.End(waiting);
            if (Current(deadLife, false) is not { } dead) return;
            dead.Respawn();
            uint life = dead.PlayerPawn.Raw;

            // 延迟一帧，等待模型物理实体构建完毕
            _plugin.AddTimer(0.1f, () =>
            {
                if (Current(life, true) is not { } player) return;
                var newPawn = player.PlayerPawn.Value;
                if (newPawn == null) return;

                // 1. 传送坐标
                if (targetPos != null && targetAng != null)
                    newPawn.Teleport(targetPos, targetAng, new Vector(0, 0, 0));
                else if (locationType != 1)
                    CaotaiCupUtils.PrintToChat(player, "原定复活位置不可用，已改在己方出生点复活。");

                // 2. 发放满配神装
                if (_temporaryKit!=null) GiveTemporaryKit(player,newPawn);
                else {
                player.RemoveWeapons();
                player.GiveNamedItem("item_assaultsuit"); // 全甲

                Random rnd = new Random();
                if (player.TeamNum == (byte)CsTeam.Terrorist)
                {
                    player.GiveNamedItem("weapon_knife");
                    player.GiveNamedItem("weapon_glock");
                    player.GiveNamedItem("weapon_ak47");
                    string[] nades = { "weapon_smokegrenade", "weapon_molotov", "weapon_hegrenade", "weapon_flashbang" };
                    player.GiveNamedItem(nades[rnd.Next(nades.Length)]);
                }
                else if (player.TeamNum == (byte)CsTeam.CounterTerrorist)
                {
                    player.GiveNamedItem("weapon_knife");
                    player.GiveNamedItem("weapon_usp_silencer");
                    player.GiveNamedItem("weapon_m4a1_silencer");
                    string[] nades = { "weapon_smokegrenade", "weapon_incgrenade", "weapon_hegrenade", "weapon_flashbang" };
                    player.GiveNamedItem(nades[rnd.Next(nades.Length)]);
                }

                }
                // 3. 设置血量与锁血无敌
                int finalRespawnHp = CaotaiCupUtils.ClampModuleSetHealth(_plugin, targetHp);
                CaotaiCupUtils.ApplyModuleSetHealth(_plugin, newPawn, finalRespawnHp);

                if (invincibilityTime > 0)
                {
                    var protection = new HpLock(life, finalRespawnHp, epoch);
                    _lockedHpPlayers[controller] = protection;
                    // 如果给了无敌时间，给玩家一个屏幕提示更爽
                    CaotaiCupUtils.PrintToChat(player, $"[\u0006秽土转生\u0001] 你已复活，并获得了 \u0004{invincibilityTime}\u0001 秒的无敌时间！");

                    _plugin.AddTimer(invincibilityTime, () =>
                    {
                        if (!_lockedHpPlayers.TryGetValue(controller, out var active) ||
                            !ReferenceEquals(active, protection)) return;
                        _lockedHpPlayers.Remove(controller);
                        if (Current(life, true) is { } player)
                        {
                            CaotaiCupUtils.PrintToChat(player, "[\u0006秽土转生\u0001] 无敌时间结束！");
                        }
                    });
                }
                else
                {
                    CaotaiCupUtils.PrintToChat(player, "[\u0006秽土转生\u0001] 你已复苏，重返战场！");
                }
            });
        });
    }

    // --- 模式 2：死亡自爆 ---
    private void ExecuteExplosion(CCSPlayerController player, int damage, float radius)
    {
        var pawn = player.PlayerPawn.Value;
        if (pawn == null) return;

        if (pawn.AbsOrigin is not { } origin) return;
        Vector center = new Vector(origin.X, origin.Y, origin.Z);
        ModifierVisualEffects.Flash(ModifierVisualEffects.Explosion, center);

        foreach (var enemy in Utilities.GetPlayers())
        {
            if (enemy == null || !enemy.IsValid || !enemy.PawnIsAlive || enemy.TeamNum == player.TeamNum) continue;

            var enemyPawn = enemy.PlayerPawn.Value;
            if (enemyPawn is not { IsValid: true, AbsOrigin: { } position }) continue;

            float distance = (position - center).Length();
            if (distance <= radius)
            {
                int newHp = enemyPawn.Health - damage;
                if (newHp <= 0 && !CaotaiCupUtils.IsHpCapEnabled(_plugin))
                {
                    enemyPawn.Health = 1;
                    enemy.CommitSuicide(false, true);
                }
                else
                {
                    CaotaiCupUtils.ApplyModuleHealth(_plugin, enemyPawn, newHp);
                }
            }
        }
    }

    // --- 接口信息实现 ---
    public string GetHelpEntry() => "/1hp - 秽土转生与亡语自爆管理";

    public string GetStatusInfo() => _config.OneHp.Enabled ? $"已开启 (阵营:{_config.OneHp.Target.ToUpper()} 模式:{_config.OneHp.Mode})" : "已禁用";

    public string? GetPublicConfigInfo() => _config.OneHp.Enabled ? $"命运法则: \u0004{_config.OneHp.Target.ToUpper()}\u0001 阵营触发特殊亡语" : null;

    public string GetFeatureDescription()
    {
        if (!_config.OneHp.Enabled)
            return "战场目前没有奇迹降临，倒下即是结束。";

        string target = _config.OneHp.Target.ToUpper() == "ALL" ? "所有" : _config.OneHp.Target.ToUpper();
        string detail = "";

        if (_config.OneHp.Mode == 1)
        {
            string loc = _config.OneHp.Arg1 == 0 ? "原地" : (_config.OneHp.Arg1 == 1 ? "己方老家" : "敌人老家");
            detail = $"受到致命伤倒下后，你的灵魂不会消散！\n在等待 {Math.Round(_config.OneHp.Arg2, 1)} 秒后，你将在 \u0004[{loc}]\u0001 带着全甲与随机道具秽土转生！\n重生后拥有 {Math.Round(_config.OneHp.Arg3)} 点血量及 {Math.Round(_config.OneHp.Arg4, 1)} 秒无敌！";
        }
        else if (_config.OneHp.Mode == 2)
        {
            detail = "倒下时将引爆体内的复仇之力，对周围一定范围内的敌人造成伤害。";
        }

        return $"【命运转生法则】当 {target} 阵营的玩家受到致命伤害时将触发奇迹：\n{detail}\n(注：此效果每位玩家每回合仅限触发一次，且若倒下时为全队最后一名存活者，奇迹将无法发动。)";
    }
}
