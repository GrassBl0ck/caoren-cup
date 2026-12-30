using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Admin;
using System;
using System.Linq;
using CounterStrikeSharp.API.Modules.Events;
using Timer = CounterStrikeSharp.API.Modules.Timers.Timer;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaotaiCup.Features;

public class BombQuizFeature : ICaorenFeature
{
    public string FeatureName => "黑客攻防(动态下包测验)";

    private CaotaiCupPlugin _plugin = null!;
    private BombQuizSettings _settings = null!;
    private readonly Random _rng = new();

    // Each delayed action belongs to one plant, even if another starts in the same round.
    internal sealed class Attempt(string answer)
    {
        internal bool Pending { get; private set; } = true;
        internal bool Survival { get; private set; }

        internal bool TryAnswer(CsTeam team, string? text)
        {
            if (!Pending || team is not (CsTeam.Terrorist or CsTeam.CounterTerrorist) || text?.Trim() != answer)
                return false;
            Pending = false;
            Survival = team == CsTeam.CounterTerrorist;
            return true;
        }

        internal bool TryExpire()
        {
            if (!Pending) return false;
            Pending = false;
            Survival = true;
            return true;
        }
    }

    private Attempt? _attempt;
    private Timer? _promptTimer;
    private Timer? _answerTimer;
    private Timer? _survivalTimer;
    private Timer? _drainTimer;

    // 常量：表示 CT 延迟采用动态计算模式
    private const float AUTO_CT_DELAY = -999f;

    public void Init(CaotaiCupPlugin plugin)
    {
        _plugin = plugin;
        _plugin.AddCommand("css_bq", "黑客攻防设置", OnCommandBq);

        _plugin.RegisterEventHandler<EventRoundStart>(OnRoundStart);
        _plugin.RegisterEventHandler<EventRoundEnd>((_, _) => { ClearAllState(); return HookResult.Continue; });
        _plugin.RegisterListener<Listeners.OnMapEnd>(ClearAllState);
        _plugin.RegisterEventHandler<EventBombPlanted>(OnBombPlanted);
        _plugin.RegisterEventHandler<EventPlayerChat>(OnPlayerChat);
        _plugin.RegisterEventHandler<EventBombDefused>(OnBombDefused);
        _plugin.RegisterEventHandler<EventBombExploded>(OnBombExploded);
        _plugin.RegisterEventHandler<EventPlayerDeath>(OnPlayerDeath);
    }

    public void OnConfigParsed(CaotaiCupConfig config)
    {
        _settings = config.BombQuiz;
        if (!_settings.Enabled) ClearAllState();
    }

    public void OnUnload() => ClearAllState();

    public void SetEnabled(bool enabled)
    {
        _settings.Enabled = enabled;
        if (!enabled) ClearAllState();
        _plugin.SaveConfig();
    }

    // --- 集成指令处理器 ---
    private void OnCommandBq(CCSPlayerController? player, CommandInfo info)
    {
        if (player != null && !AdminManager.PlayerHasPermissions(player, "@css/root"))
        {
            CaotaiCupUtils.PrintToChat(player, "无权限执行此指令。");
            return;
        }

        var args = Enumerable.Range(1, info.ArgCount - 1).Select(info.GetArg).ToArray();
        if (args.Length == 1 && args[0].ToLowerInvariant() is "0" or "off" or "false")
        {
            _plugin.TakeOverTemporary("quiz");
            SetEnabled(false);
            CaotaiCupUtils.PrintToChatAll("黑客攻防已关闭。");
            return;
        }

        if (!TryParseQuiz(args, out int type, out float overTime, out float ctDelay))
        {
            CaotaiCup.Contracts.CaotaiCupCommandHelp.Reply(player, "/bq");
            return;
        }

        _plugin.TakeOverTemporary("quiz");
        _settings.Enabled = true;
        _settings.QuizType = type;
        _settings.OverrideTime = overTime;
        _settings.CtDelay = ctDelay;
        _plugin.SaveConfig();

        string ctDelayStr = ctDelay == AUTO_CT_DELAY ? "动态公式(0.1*时间+0.4)" : $"{ctDelay}s";
        string overTimeStr = overTime > 0 ? overTime + "s" : "跟随题型自动";

        CaotaiCupUtils.PrintToChatAll($"黑客攻防已更新 -> 题库: \u0004{type}\u0001 | 时间: \u0004{overTimeStr}\u0001 | CT延迟: \u0004{ctDelayStr}\u0001");
    }

    internal static bool TryParseQuiz(IReadOnlyList<string> args, out int type, out float overTime, out float ctDelay)
    {
        type = 0;
        overTime = 0f;
        ctDelay = AUTO_CT_DELAY;
        return args.Count is >= 1 and <= 3 &&
            args[0].All(c => c is >= '1' and <= '7') && int.TryParse(args[0], out type) &&
            (args.Count < 2 || CaotaiCupUtils.TryParseFiniteFloat(args[1], out overTime)) &&
            (args.Count < 3 || CaotaiCupUtils.TryParseFiniteFloat(args[2], out ctDelay));
    }

    // --- 动态题库与默认时间生成器 ---
    private void GenerateQuestion(out string text, out string ans, out float defaultTime)
    {
        string typeStr = _settings.QuizType.ToString();
        char chosenChar = typeStr[_rng.Next(typeStr.Length)];
        int actualType = chosenChar - '0';

        int a, b;
        switch (actualType)
        {
            case 1:
                a = _rng.Next(10, 100); b = _rng.Next(10, 100);
                if (a < b) (a, b) = (b, a);
                if (_rng.Next(2) == 0) { text = $"{a} + {b}"; ans = (a + b).ToString(); }
                else { text = $"{a} - {b}"; ans = (a - b).ToString(); }
                defaultTime = 4f; break;
            case 2:
                a = _rng.Next(10, 100); b = _rng.Next(2, 10);
                text = $"{a} * {b}"; ans = (a * b).ToString();
                defaultTime = 7f; break;
            case 3:
                a = _rng.Next(100, 1000); b = _rng.Next(100, 1000);
                if (a < b) (a, b) = (b, a);
                if (_rng.Next(2) == 0) { text = $"{a} + {b}"; ans = (a + b).ToString(); }
                else { text = $"{a} - {b}"; ans = (a - b).ToString(); }
                defaultTime = 9f; break;
            case 4:
                a = _rng.Next(10, 100); b = _rng.Next(2, 10);
                text = $"{a} / {b} (保留整数)"; ans = (a / b).ToString();
                defaultTime = 5f; break;
            case 5:
                a = _rng.Next(100, 1000); b = _rng.Next(2, 10);
                text = $"{a} / {b} (保留整数)"; ans = (a / b).ToString();
                defaultTime = 9f; break;
            case 6:
                a = _rng.Next(10, 100); b = _rng.Next(11, 20);
                text = $"{a} * {b}"; ans = (a * b).ToString();
                defaultTime = 12f; break;
            case 7:
                a = _rng.Next(1, 10); b = _rng.Next(1, 10);
                text = $"{a} + {b}"; ans = (a + b).ToString();
                defaultTime = 2.25f; break;
            default:
                text = "1 + 1"; ans = "2"; defaultTime = 5f; break;
        }
    }

    // --- 核心事件逻辑 ---
    private HookResult OnRoundStart(EventRoundStart @event, GameEventInfo info)
    {
        ClearAllState();
        return HookResult.Continue;
    }

    private HookResult OnBombPlanted(EventBombPlanted @event, GameEventInfo info)
    {
        if (!_settings.Enabled) return HookResult.Continue;

        ClearAllState();
        GenerateQuestion(out string qText, out string answer, out float defaultTime);
        var attempt = new Attempt(answer);
        _attempt = attempt;

        // 核心公式：先计算出最终使用的答题时间 baseTime
        float baseTime = _settings.OverrideTime > 0 ? _settings.OverrideTime : defaultTime;

        // 如果 CT 延迟处于自动模式，则根据当前的 baseTime 动态计算：0.1倍答题时间 + 0.4秒
        float actualCtDelay = _settings.CtDelay == AUTO_CT_DELAY ? (0.1f * baseTime + 0.4f) : _settings.CtDelay;

        if (actualCtDelay >= 0) SendPromptToTeam(CsTeam.Terrorist, qText, baseTime);
        if (actualCtDelay <= 0) SendPromptToTeam(CsTeam.CounterTerrorist, qText, baseTime);
        float delay = Math.Abs(actualCtDelay);
        if (delay > 0 && delay < baseTime)
        {
            var delayedTeam = actualCtDelay > 0 ? CsTeam.CounterTerrorist : CsTeam.Terrorist;
            _promptTimer = _plugin.AddTimer(delay, () =>
            {
                if (_attempt != attempt || !attempt.Pending) return;
                _promptTimer = null;
                SendPromptToTeam(delayedTeam, qText, baseTime - delay);
            });
        }

        _answerTimer = _plugin.AddTimer(baseTime, () =>
        {
            if (_attempt != attempt || !attempt.TryExpire()) return;
            _answerTimer = null;
            StopQuestionTimers();
            FailCurrentPlant(attempt, "答题超时", true);
        });

        return HookResult.Continue;
    }

    private void SendPromptToTeam(CsTeam team, string question, float remainingTime)
    {
        if (remainingTime <= 0) return;

        string prefix = team == CsTeam.Terrorist ? "\u0007[C4加密]" : "\u000C[C4警报]";
        string action = team == CsTeam.Terrorist ? "全队请立刻输入答案维持C4" : "全队请立刻输入答案拦截C4";

        foreach (var p in Utilities.GetPlayers())
        {
            if (p != null && p.IsValid && p.TeamNum == (byte)team)
            {
                CaotaiCup.Contracts.CaotaiCupChat.PrintToGroup([p], $"{prefix} \u0001{action}: \u0004{question} = ? \u0001(限时 \u0002{Math.Round(remainingTime, 2)}秒\u0001)");
            }
        }
    }

    private HookResult OnPlayerChat(EventPlayerChat @event, GameEventInfo info)
    {
        if (!_settings.Enabled || _attempt is not { Pending: true } attempt) return HookResult.Continue;

        var speaker = Utilities.GetPlayerFromUserid(@event.Userid);
        if (speaker == null || !speaker.IsValid || !attempt.TryAnswer((CsTeam)speaker.TeamNum, @event.Text))
            return HookResult.Continue;

        StopQuestionTimers();
        if (attempt.Survival)
        {
            CaotaiCupUtils.PrintToChatAll($"\u000C[C4警报] \u0001CT方成员 \u0004{speaker.PlayerName} \u0001率先破解代码！C4已瘫痪！");
            FailCurrentPlant(attempt, "CT反向黑客入侵", false);
        }
        else
        {
            _attempt = null;
            CaotaiCupUtils.PrintToChatAll($"\u0007[C4系统] \u0001T方成员 \u0004{speaker.PlayerName} \u0001率先完成加密！C4起爆程序正常运行！");
        }
        return HookResult.Continue;
    }

    private void FailCurrentPlant(Attempt attempt, string reason, bool isTimeout)
    {
        if (_attempt != attempt) return;
        Server.ExecuteCommand("ent_remove planted_c4");
        if (_attempt != attempt) return;

        if (isTimeout) CaotaiCupUtils.PrintToChatAll("\u0002[C4系统] 双方均未在限时内完成破解！C4系统死机！");
        CaotaiCupUtils.PrintToChatAll($"\u0004[生存战触发] \u0001由于 {reason}，C4已被移除！");
        CaotaiCupUtils.PrintToChatAll($"\u0004[生存战触发] \u0001杀光对方！CT将在 \u0002{_settings.SurvivalTimeoutSeconds}\u0001 秒后强制获胜。");

        foreach (var p in Utilities.GetPlayers())
        {
            // A native operation can synchronously end the round.
            if (_attempt != attempt) return;
            if (p == null || !p.IsValid || p.TeamNum != (int)CsTeam.CounterTerrorist) continue;
            if (!p.PawnIsAlive) p.Respawn();
            if (_attempt != attempt) return;
            if (p.IsValid && p.PawnIsAlive && p.TeamNum == (int)CsTeam.CounterTerrorist && p.PlayerPawn.Value is { } pawn)
                CaotaiCupUtils.ApplyModuleSetHealth(_plugin, pawn, 100);
        }

        if (_attempt != attempt) return;
        if (_settings.TDrainDamage > 0)
            _drainTimer = _plugin.AddTimer(1.0f, () => DrainHealth(attempt), TimerFlags.REPEAT);
        _survivalTimer = _plugin.AddTimer(_settings.SurvivalTimeoutSeconds, () =>
        {
            if (_attempt != attempt) return;
            _survivalTimer = null;
            ResolveSurvival(timeout: true);
        });
    }

    private void DrainHealth(Attempt attempt)
    {
        if (_attempt != attempt) return;
        int minHp = CaotaiCupUtils.GetHpCapMin(_plugin, 1);
        foreach (var p in Utilities.GetPlayers())
        {
            if (_attempt != attempt) return;
            if (p is not { IsValid: true, PawnIsAlive: true } || p.TeamNum != (int)CsTeam.Terrorist
                || p.PlayerPawn.Value is not { } pawn || pawn.Health <= minHp) continue;
            CaotaiCupUtils.ApplyModuleHealth(_plugin, pawn, Math.Max(minHp, pawn.Health - _settings.TDrainDamage));
        }
    }

    private HookResult OnPlayerDeath(EventPlayerDeath @event, GameEventInfo info)
    {
        if (_attempt is { Survival: true }) ResolveSurvival(timeout: false);
        return HookResult.Continue;
    }

    private void ResolveSurvival(bool timeout)
    {
        bool tAlive = false, ctAlive = false;
        foreach (var p in Utilities.GetPlayers())
        {
            if (p is not { IsValid: true, PawnIsAlive: true }) continue;
            if (p.TeamNum == (int)CsTeam.Terrorist) tAlive = true;
            if (p.TeamNum == (int)CsTeam.CounterTerrorist) ctAlive = true;
        }
        if (tAlive && ctAlive && !timeout) return;

        ClearAllState();
        if (tAlive && ctAlive)
        {
            CaotaiCupUtils.PrintToChatAll("\u0002生存战超时！T方任务失败，判定 CT 获胜。");
            Server.ExecuteCommand("css_slay @t");
        }
        else if (ctAlive)
        {
            CaotaiCupUtils.PrintToChatAll("\u000CCT 肃清了敌人，赢得了生存战！");
            Server.ExecuteCommand("terminate_round 0 2");
        }
        else if (tAlive)
        {
            CaotaiCupUtils.PrintToChatAll("\u0007T 肃清了敌人，赢得了生存战！");
            Server.ExecuteCommand("terminate_round 0 3");
        }
    }

    private HookResult OnBombDefused(EventBombDefused @event, GameEventInfo info) { ClearAllState(); return HookResult.Continue; }
    private HookResult OnBombExploded(EventBombExploded @event, GameEventInfo info) { ClearAllState(); return HookResult.Continue; }

    private void StopQuestionTimers()
    {
        _promptTimer?.Kill();
        _promptTimer = null;
        _answerTimer?.Kill();
        _answerTimer = null;
    }

    private void ClearAllState()
    {
        _attempt = null;
        StopQuestionTimers();
        _survivalTimer?.Kill();
        _survivalTimer = null;
        _drainTimer?.Kill();
        _drainTimer = null;
    }

    // --- 接口实现 ---
    public string GetHelpEntry() => "/bq - 控制黑客攻防(下包测验/生存战)";

    public string GetStatusInfo() => _settings.Enabled ? $"已开启 (题库:{_settings.QuizType} 时间:{(_settings.OverrideTime > 0 ? _settings.OverrideTime + "s" : "自动")} CT延迟:{(_settings.CtDelay == AUTO_CT_DELAY ? "自动" : _settings.CtDelay + "s")})" : "已禁用";

    public string? GetPublicConfigInfo() => _settings.Enabled ? $"黑客攻防：安放 C4 后，T 和 CT 两队抢答算术题" : null;

    public string GetFeatureDescription()
    {
        if (!_settings.Enabled) return "C4炸弹起爆逻辑目前一切正常。";

        string ctInfo = _settings.CtDelay == AUTO_CT_DELAY ? "CT方收到题目的延迟时间将根据题目的长短\u0004动态调整\u0001。" :
                        (_settings.CtDelay > 0 ? $"CT方会比T方晚 \u0004{_settings.CtDelay}\u0001 秒收到题目，处于劣势。" :
                        (_settings.CtDelay < 0 ? $"CT方会比T方提前 \u0004{Math.Abs(_settings.CtDelay)}\u0001 秒收到题目，占尽先机！" : "双方将同时收到题目！"));

        return $"【黑客密码战】T 方安放 C4 后，双方队员会在聊天栏收到一道算术题。限时内可多次作答，队内任意一人答对即可。\n" +
               $"- 若\u0004T 方队员\u0001率先答对：C4成功加密，正常进行起爆倒计时。\n" +
               $"- 若\u0004CT 方队员\u0001率先答对：C4被反向入侵失效，直接进入生存战大乱斗！\n" +
               $"- 若\u0004超时无人答对\u0001：系统死机，C4失效，进入生存战。\n{ctInfo}";
    }
}
