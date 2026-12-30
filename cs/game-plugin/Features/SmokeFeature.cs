using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Events;
using CounterStrikeSharp.API.Modules.Utils;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Admin;
using System;
using System.Collections.Generic;
using System.Linq;

namespace CaotaiCup.Features;

public class SmokeFeature : ICaorenFeature
{
    public string FeatureName => "Smoke (高级烟雾控制)";

    private CaotaiCupPlugin _plugin = null!;
    private SmokeSettings _settings = null!;
    private int _roundEpoch;
    private bool _roundEnded;
    private int _timerGeneration;

    private CounterStrikeSharp.API.Modules.Timers.Timer? _effectTimer = null;
    private const string PainSoundPath = "sounds/player/damage/male/pain01.vsnd";

    public void Init(CaotaiCupPlugin plugin)
    {
        _plugin = plugin;

        // 注册整合型控制台指令
        plugin.AddCommand("css_smoke", "设置烟雾弹: css_smoke <t/ct/all/0> <持续时间/-> <正回血负扣血>", OnCommandSmoke);

        plugin.RegisterEventHandler<EventSmokegrenadeDetonate>(OnSmokeDetonate);
        plugin.RegisterListener<Listeners.OnMapEnd>(OnUnload);
        plugin.RegisterEventHandler<EventRoundStart>(OnRoundStart);
        plugin.RegisterEventHandler<EventRoundEnd>(OnRoundEnd);
    }

    public void OnConfigParsed(CaotaiCup.CaotaiCupConfig config)
    {
        _settings = config.Smoke;
    }

    public void OnUnload()
    {
        _roundEnded = true;
        _roundEpoch++;
        StopEffectTimer();
    }

    public void SetEnabled(bool enabled)
    {
        _settings.Enabled = enabled;
        if (!enabled)
        {
            // Invalidate both pending detonation checks and scheduled removals.
            _roundEpoch++;
            StopEffectTimer();
        }
        else if (_effectTimer == null) StartEffectTimer();
    }

    // --- 核心指令逻辑 ---

    private void OnCommandSmoke(CCSPlayerController? player, CommandInfo info)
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

            _plugin.TakeOverTemporary("smoke");
            SetEnabled(false);
            _plugin.SaveConfig();
            CaotaiCupUtils.PrintToChatAll(CaotaiCupUtils.FormatChangeMessage("模块控制", FeatureName, $"{ChatColors.Red}已禁用"));
            return;
        }

        // 2. 参数解析
        if (info.ArgCount != 4)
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

        // 解析时长
        float duration = _settings.Duration;
        string arg2 = info.GetArg(2);
        if (!CaotaiCupUtils.TryParseOptionalFloat(arg2, _settings.Duration, out duration) || duration <= 0)
        { PrintUsage(player); return; }

        // 解析血量变动 (正数回血，负数扣血)
        if (!CaotaiCupUtils.TryParseOptionalInt(info.GetArg(3), _settings.HealthChangePerSecond, out int hpChange))
        {
            PrintUsage(player);
            return;
        }

        // 应用配置
        _plugin.TakeOverTemporary("smoke");
        _settings.Target = target;
        _settings.Duration = duration;
        _settings.HealthChangePerSecond = hpChange;
        _settings.Enabled = true;

        _plugin.SaveConfig();

        StartEffectTimer();

        string durationStr = duration > 0 ? $"{duration}秒" : "默认时长";
        string effectStr = hpChange > 0 ? $"{ChatColors.Green}恢复生命 {hpChange}/秒" : (hpChange < 0 ? $"{ChatColors.Red}受到伤害 {Math.Abs((long)hpChange)}/秒" : "无影响");

        CaotaiCupUtils.PrintToChatAll($" {ChatColors.Green}[草台杯]{ChatColors.Default} {FeatureName} 启用!");
        CaotaiCupUtils.PrintToChatAll($" 目标:{ChatColors.Green}{target.ToUpper()}{ChatColors.Default} | 时长:{durationStr} | 效果:{effectStr}{ChatColors.Default}");
    }

    private static void PrintUsage(CCSPlayerController? player) =>
        CaotaiCup.Contracts.CaotaiCupCommandHelp.Reply(player, "/smoke");

    // --- 游戏核心逻辑 ---

    private HookResult OnRoundStart(EventRoundStart @event, GameEventInfo info)
    {
        _roundEnded = false;
        _roundEpoch++;
        StartEffectTimer();
        return HookResult.Continue;
    }

    private HookResult OnRoundEnd(EventRoundEnd @event, GameEventInfo info)
    {
        _roundEnded = true;
        _roundEpoch++;
        StopEffectTimer();
        return HookResult.Continue;
    }

    internal static bool SameSmoke(uint expected, uint actual, int epoch, int currentEpoch) =>
        epoch == currentEpoch && expected is not (0 or uint.MaxValue) && expected == actual;

    private HookResult OnSmokeDetonate(EventSmokegrenadeDetonate @event, GameEventInfo info)
    {
        if (_roundEnded || !_settings.Enabled || _settings.Duration <= 0) return HookResult.Continue;

        var thrower = @event.Userid;
        if (thrower == null || !thrower.IsValid) return HookResult.Continue;

        if (!IsTarget(thrower)) return HookResult.Continue;

        // Capture the exact handle before delaying. A nearby smoke is not a substitute.
        var settings = _settings;
        var visuals = _plugin.Visuals;
        var epoch = _roundEpoch;
        int index = @event.Entityid;
        CSmokeGrenadeProjectile? source = null;
        if (index > 0)
        {
            source = Utilities.GetEntityFromIndex<CSmokeGrenadeProjectile>(index);
            if (source is not { IsValid: true, DesignerName: "smokegrenade_projectile" })
                return HookResult.Continue;
        }
        else
        {
            // With no index, only accept an unambiguous candidate from this thrower.
            var origin = new Vector(@event.X, @event.Y, @event.Z);
            foreach (var candidate in Utilities.FindAllEntitiesByDesignerName<CSmokeGrenadeProjectile>("smokegrenade_projectile"))
            {
                if (candidate is not { IsValid: true, AbsOrigin: { } at } ||
                    candidate.Thrower.Raw != thrower.PlayerPawn.Raw || GetDistance(at, origin) >= 50) continue;
                if (source != null) return HookResult.Continue;
                source = candidate;
            }
        }
        if (source == null) return HookResult.Continue;
        var handle = new CHandle<CSmokeGrenadeProjectile>(source.EntityHandle.Raw);
        var end = Server.CurrentTime + .1f + settings.Duration;
        void CheckSmoke(int retries)
        {
            if (!ReferenceEquals(settings, _settings) || !settings.Enabled ||
                handle.Value is not { IsValid: true } smoke ||
                !SameSmoke(handle.Raw, smoke.EntityHandle.Raw, epoch, _roundEpoch)) return;
            float remaining = end - Server.CurrentTime;
            if (remaining <= 0) return;
            if (!smoke.DidSmokeEffect)
            {
                if (retries > 0) _plugin.AddTimer(.1f, () => CheckSmoke(retries - 1), TimerFlags.STOP_ON_MAPCHANGE);
                return;
            }
            visuals?.Smoke(smoke, remaining);
            if (settings.Duration >= 21.5f) return;
            _plugin.AddTimer(remaining, () =>
            {
                if (ReferenceEquals(settings, _settings) && settings.Enabled &&
                    handle.Value is { IsValid: true } active &&
                    SameSmoke(handle.Raw, active.EntityHandle.Raw, epoch, _roundEpoch)) active.Remove();
            }, TimerFlags.STOP_ON_MAPCHANGE);
        }
        _plugin.AddTimer(.1f, () => CheckSmoke(2), TimerFlags.STOP_ON_MAPCHANGE);

        return HookResult.Continue;
    }

    private void StartEffectTimer()
    {
        StopEffectTimer();
        if (_roundEnded || !_settings.Enabled || _settings.HealthChangePerSecond == 0) return;
        int generation = _timerGeneration;
        _effectTimer = _plugin.AddTimer(
            1.0f,
            () =>
            {
                if (generation == _timerGeneration)
                    _plugin.MeasurePerformance("Smoke.Timer", OnEffectTick);
            },
            TimerFlags.REPEAT);
    }

    private void StopEffectTimer()
    {
        _timerGeneration++;
        _effectTimer?.Kill();
        _effectTimer = null;
    }

    private void OnEffectTick()
    {
        if (!_settings.Enabled || _settings.HealthChangePerSecond == 0) return;

        var activeSmokes = new List<Vector>();
        var smokes = Utilities.FindAllEntitiesByDesignerName<CSmokeGrenadeProjectile>("smokegrenade_projectile");
        foreach (var s in smokes)
        {
            if (s != null && s.IsValid && s.DidSmokeEffect && s.AbsOrigin != null)
                activeSmokes.Add(s.AbsOrigin);
        }

        if (activeSmokes.Count == 0) return;

        foreach (var p in Utilities.GetPlayers())
        {
            if (p == null || !p.IsValid || !p.PawnIsAlive) continue;
            if (!IsTarget(p)) continue;

            var pawn = p.PlayerPawn.Value;
            if (pawn == null || pawn.AbsOrigin == null) continue;

            Vector pPos = new Vector(pawn.AbsOrigin.X, pawn.AbsOrigin.Y, pawn.AbsOrigin.Z + 40);
            bool inSmoke = false;

            foreach (var sPos in activeSmokes)
            {
                if (GetDistance(pPos, sPos) <= _settings.BaseRadius)
                {
                    inSmoke = true;
                    break;
                }
            }

            if (inSmoke)
            {
                ApplyHealthChange(p, pawn, _settings.HealthChangePerSecond);
            }
        }
    }

    public IReadOnlyDictionary<string, long> CapturePerformanceRuntimeCounts() =>
        new Dictionary<string, long>
        {
            ["TimerActive"] = _effectTimer is null ? 0 : 1,
            ["ActiveSmokeProjectiles"] = Utilities
                .FindAllEntitiesByDesignerName<CSmokeGrenadeProjectile>("smokegrenade_projectile")
                .LongCount(smoke => smoke is not null && smoke.IsValid && smoke.DidSmokeEffect)
        };

    private void ApplyHealthChange(CCSPlayerController player, CCSPlayerPawn pawn, int change)
    {
        // Smoke writes health directly, so the native damage listener cannot see it.
        if (change < 0 && _plugin.ClassicPresets.HasRoundShotImmunity(pawn, Server.CurrentTime)) return;
        int currentHp = pawn.Health;
        int newHp = (int)Math.Min(int.MaxValue, (long)currentHp + change); // 核心：+ 为回血，- 为扣血

        if (change > 0) // 回血逻辑
        {
            int maxHp = pawn.MaxHealth > 0 ? pawn.MaxHealth : 100;
            maxHp = CaotaiCupUtils.GetHpCapMax(_plugin, maxHp);
            if (currentHp >= maxHp) return;
            if (newHp > maxHp) newHp = maxHp;
        }
        else if (change < 0)
        {
            int minHp = CaotaiCupUtils.GetHpCapMin(_plugin, 0);
            if (CaotaiCupUtils.IsHpCapEnabled(_plugin) && currentHp <= minHp) return;
            if (CaotaiCupUtils.IsHpCapEnabled(_plugin) && newHp < minHp) newHp = minHp;
        }

        if (newHp <= 0 && !CaotaiCupUtils.IsHpCapEnabled(_plugin)) // 致死逻辑
        {
            pawn.CommitSuicide(false, true);
            CaotaiCupUtils.PrintToChatAll($" {ChatColors.Red}☠ {player.PlayerName} {ChatColors.Default}在烟雾中窒息而亡！");
        }
        else if (newHp != currentHp)
        {
            CaotaiCupUtils.ApplyModuleHealth(_plugin, pawn, newHp);
            newHp = pawn.Health;
            _plugin.Visuals?.SmokeContact(player, newHp - currentHp);

            // 只有扣血(change < 0)时才播放受伤音效
            if (change < 0 && _settings.PlaySound)
            {
                CaotaiCup.Contracts.CaotaiCupAudioAccess.Play("gameplay.smoke.pain", [player]);
            }
        }
    }

    private bool IsTarget(CCSPlayerController player)
    {
        if (_settings.Target == "all") return player.Team is CsTeam.Terrorist or CsTeam.CounterTerrorist;
        if (_settings.Target == "t" && player.Team == CsTeam.Terrorist) return true;
        if (_settings.Target == "ct" && player.Team == CsTeam.CounterTerrorist) return true;
        return false;
    }

    private float GetDistance(Vector v1, Vector v2)
    {
        if (v1 == null || v2 == null) return 99999f;
        float dx = v1.X - v2.X;
        float dy = v1.Y - v2.Y;
        float dz = v1.Z - v2.Z;
        return (float)Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    // --- 接口实现 ---

    public string GetHelpEntry()
    {
        return $" {ChatColors.Green}/smoke{ChatColors.Default} : 查看并设置 高级烟雾 模块";
    }

    public string GetStatusInfo()
    {
        if (!_settings.Enabled) return $"Smoke: {ChatColors.Red}已禁用{ChatColors.Default}";
        string dur = _settings.Duration > 0 ? $"{_settings.Duration}s" : "默认";
        string dmg = _settings.HealthChangePerSecond > 0 ? $"回血{_settings.HealthChangePerSecond}/s" : (_settings.HealthChangePerSecond < 0 ? $"扣血{Math.Abs((long)_settings.HealthChangePerSecond)}/s" : "无");
        return $"Smoke: {ChatColors.Green}启用{ChatColors.Default} | 目标:{_settings.Target.ToUpper()} | 时长:{dur} | 效果:{dmg}";
    }

    public string? GetPublicConfigInfo()
    {
        if (!_settings.Enabled) return null;

        string durText = _settings.Duration > 0 ? $"时长变为 {_settings.Duration}秒" : "";
        string dmgText = "";

        if (_settings.HealthChangePerSecond < 0) dmgText = $"在烟中每秒扣除 {Math.Abs((long)_settings.HealthChangePerSecond)} HP";
        else if (_settings.HealthChangePerSecond > 0) dmgText = $"在烟中每秒恢复 {_settings.HealthChangePerSecond} HP";

        string combined = string.Join("，且", new[] { durText, dmgText }.Where(s => !string.IsNullOrEmpty(s)));
        string target = _settings.Target == "all" ? "全员" : $"{_settings.Target.ToUpper()} 阵营";

        return string.IsNullOrEmpty(combined) ? null : $"[异变烟雾] {target} 的烟雾{combined}。";
    }

    public string GetFeatureDescription()
    {
        return " [Smoke] 高级烟雾控制模块。\n" +
               " - 可以控制特定阵营投掷的烟雾弹的存在时长。\n" +
               " - 可以将烟雾变为'毒烟'(进烟扣血) 或 '奶烟'(进烟回血)。\n" +
               " - 负数为扣血，正数为回血。利用此功能改变烟雾掩体地位！";
    }
}
