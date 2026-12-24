using CaorenCup.Contracts;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Extensions;

namespace CaorenCup.Gamemodes.Chaos;

internal enum WarningKind { Lethal, Control, Transition, Notice }
internal readonly record struct ModifierBadge(string State, string Caption = "");

internal sealed class RouletteFrame
{
    public string Phase = "", Left = "", Right = "", Tone = "";
    public double Meter = -1;
    public int Stacks = -1;
    public readonly Dictionary<string, ModifierBadge> Badges = [];
    private readonly List<(WarningKind Priority, string Text)> _warnings = [];

    public void Warn(WarningKind priority, string text)
    {
        if (text.Length == 0 || _warnings.Any(w => w.Text == text)) return;
        int index = _warnings.FindIndex(w => w.Priority > priority);
        if (index < 0) index = _warnings.Count;
        if (index >= 2) return;
        _warnings.Insert(index, (priority, text));
        if (_warnings.Count > 2) _warnings.RemoveAt(2);
    }

    public string Alert(int index) => index < _warnings.Count ? _warnings[index].Text : "";

    public void HidePersonal()
    {
        Left = Right = Tone = "";
        Stacks = -1;
        Meter = -1;
        Badges.Clear();
        _warnings.Clear();
    }

    public void Ninja(int charge)
    {
        Stacks = Math.Clamp(charge, 0, 3);
        Tone = Stacks switch { 1 => "Blue", 2 => "Violet", 3 => "Gold", _ => "" };
        Left = $"剑气蓄力   {Stacks} / 3";
        Right = Stacks == 3 ? "穿透 · 最多反弹 3 次" : "空中撞墙蓄力";
    }

    public void Ticket(double remaining, string key)
    {
        Meter = Math.Clamp(remaining / 8, 0, 1);
        Left = $"门票   {remaining:F1} 秒";
        Right = $"[{key}]   传送";
        Tone = "Blue";
    }

    public void Traffic(int light, double remaining, bool punished)
    {
        string signal = light switch { 0 => "绿灯", 1 => "黄灯", _ => "红灯" };
        Phase = $"{Phase}   {signal}   {Math.Max(0, remaining):F1} 秒".Trim();
        Tone = light switch { 0 => "Mint", 1 => "Gold", _ => "Danger" };
        Left = light == 2 ? "停步停火" : "可移动射击";
        Right = "可安拆包";
        if (light == 1) Warn(WarningKind.Control, "准备停止");
        if (punished) Warn(WarningKind.Control, "违规冻结 · 绿灯解冻");
    }

    public void Hunt(bool hunting, double left)
    {
        Phase = $"{(hunting ? "猎杀" : "侦察")}   {left:F1} 秒";
        Tone = hunting ? "Danger" : "Blue";
        Meter = left / 6;
        Left = hunting ? "完全隐身" : "侦察范围 1200";
        Right = hunting ? "保留枪声和安拆声" : "留意敌方轮廓";
        if (left <= 1) Warn(WarningKind.Transition, hunting ? "即将进入侦察" : "即将进入猎杀");
    }

    public void Ledger(bool marked, double left)
    {
        Phase = $"死神结算   {left:F1} 秒";
        if (!marked) return;
        Left = "待死亡";
        Right = "给未标记敌人施印自救";
        Tone = "Danger";
        if (left <= 3) Warn(WarningKind.Lethal, $"{left:F1} 秒后死亡");
    }

    public void Air(int delta)
    {
        Left = delta switch { > 0 => "供氧", < 0 => "缺氧", _ => "烟洞 · 暂停供氧" };
        Right = $"{delta:+0;-0;0} HP / 秒";
        Tone = delta switch { > 0 => "Mint", < 0 => "Danger", _ => "" };
    }

    public void Turret(BombRules.Turret turret, double now)
    {
        if (turret.LockedUntil > now)
        {
            Left = "过热 · 暂停部署";
            Right = $"{turret.LockedUntil - now:F1} 秒";
            Tone = "Danger";
            return;
        }
        Left = turret.Active ? "已部署" : "站定部署";
        Meter = turret.Active ? turret.Heat / 5 : turret.Deployment(now);
        Right = turret.Active ? $"热量   {Meter:P0}" : $"{1.5 * (1 - Meter):F1} 秒";
        Tone = turret.Active && Meter >= .8 ? "Danger" : "Gold";
    }

    public void Quiz(BombRules.Quiz quiz, RandomSkillKeys keys, uint seat, double now)
    {
        if (now >= quiz.End) return;
        Phase = $"{(quiz.Final ? "终考" : "抢答")}   {quiz.End - now:F1} 秒";
        Left = quiz.Prompt;
        Right = quiz.Answered(seat) ? "本题已作答" :
            string.Join("   ", quiz.Choices.Select((v,i) => $"[{keys.Label(i + 1)}] {v}"));
        Meter = (quiz.End - now) / (quiz.Final ? 8 : 6);
    }
}

// Only the public rule text is global. Per-viewer classes and values are never
// copied from a spectator target, and release of the inspect key captures no input.
internal sealed class RouletteHud
{
    private CCSCustomHudLayout? _layout;
    private bool _failed;
    internal bool Visible => _layout is { IsValid: true };
    private readonly Dictionary<uint, Dictionary<string, string>> _last = [];
    private string[] _items = [];

    public void Open(IReadOnlyList<ChaosRule> group)
    {
        if (_failed || _layout is { IsValid: true }) return;
        try
        {
            _last.Clear();
            var hud = _layout = Utilities.CreateEntityByName<CCSCustomHudLayout>("custom_hud_layout");
            if (hud == null) { _failed = true; return; }
            hud.StrLayout = "panorama/layout/custom_game/caoren_chaos_hud.xml";
            hud.DispatchSpawn();
            hud.SetHasClass("modeIcon", group[0].Id, true);
            hud.SetDialogVariableString("roulette", "mode", group[0].Name);
            _items = group.Skip(1).Take(3).Select(item => item.Id).ToArray();
            for (int i = 0; i < group.Count; i++)
            {
                hud.SetDialogVariableString("roulette", "rule" + i, group[i].Name + " · " + group[i].Description);
                hud.SetHasClass("copy" + i, "Present", true);
                if (i == 0) continue;
                hud.SetHasClass("mod" + i, group[i].Id, true);
                hud.SetHasClass("mod" + i, "Present", true);
            }
        }
        catch (Exception ex) { Failed(ex); }
    }

    private void Failed(Exception ex)
    {
        Console.Error.WriteLine("[草台杯] 轮盘 HUD：" + ex.Message);
        _failed = true;
        Remove();
    }

    public bool Inspect(CCSPlayerController p, bool held)
    {
        if (_layout is not { IsValid: true } hud || !_last.TryGetValue(p.EntityHandle.Raw, out var cache)) return false;
        if (held && !cache.ContainsKey("roulette")) return false;
        if (cache.ContainsKey("held") == held) return true;
        if (held) cache["held"] = ""; else cache.Remove("held");
        hud.SetHasClassForPlayer(p, "roulette", "Inspect", held);
        return true;
    }

    public bool Paint(CCSPlayerController p, RouletteFrame frame)
    {
        if (_layout is not { IsValid: true } hud) return false;
        try
        {
            uint raw = p.EntityHandle.Raw;
            if (!_last.TryGetValue(raw, out var cache)) _last[raw] = cache = [];
            void Text(string id, string value)
            {
                if (cache.GetValueOrDefault(id) == value) return;
                hud.SetDialogVariableStringForPlayer(p, "roulette", id, value);
                cache[id] = value;
            }
            void Style(string panel, string value)
            {
                var old = cache.GetValueOrDefault(panel, "");
                if (old == value) return;
                if (old != "") hud.SetHasClassForPlayer(p, panel, old, false);
                if (value != "") hud.SetHasClassForPlayer(p, panel, value, true);
                cache[panel] = value;
            }
            Text("phase", frame.Phase);
            Text("left", frame.Left);
            Text("right", frame.Right);
            Text("alert1", frame.Alert(0));
            Text("alert2", frame.Alert(1));
            Style("readout", frame.Tone);
            Style("meter", frame.Meter < 0 ? "" : "Step" + (int)Math.Round(Math.Clamp(frame.Meter, 0, 1) * 20));
            Style("diamonds", frame.Stacks < 0 ? "" : "Charge" + frame.Stacks);
            for (int i = 0; i < _items.Length; i++)
            {
                var badge = frame.Badges.GetValueOrDefault(_items[i]);
                Style("mod" + (i + 1), badge.State ?? "");
                Text("clock" + (i + 1), badge.Caption ?? "");
            }
            Style("roulette", "Shown");
            return true;
        }
        catch (Exception ex) { Failed(ex); return false; }
    }

    public void Forget(CCSPlayerController player)
    {
        if (!_last.TryGetValue(player.EntityHandle.Raw, out var cache) || _layout is not { IsValid: true } hud) return;
        Inspect(player, false);
        if (cache.Remove("roulette")) hud.SetHasClassForPlayer(player, "roulette", "Shown", false);
    }

    private void Remove()
    {
        var hud = _layout;
        _layout = null;
        _last.Clear();
        if (hud is { IsValid: true }) hud.Remove();
    }

    public void Close()
    {
        _failed = false;
        Remove();
    }
}
