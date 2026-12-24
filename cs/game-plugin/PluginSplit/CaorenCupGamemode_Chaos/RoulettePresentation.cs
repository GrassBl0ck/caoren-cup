using CaorenCup.Contracts;
using CounterStrikeSharp.API.Core;

namespace CaorenCup.Gamemodes.Chaos;

public sealed partial class ChaosPlugin
{
    private sealed partial class Festival
    {
        internal void Present(CCSPlayerController viewer, RouletteFrame frame, bool personal)
        {
            double left = Math.Max(0, clock.Seconds - Now);
            if (Timed(id))
                frame.Phase = $"T {kills[2]}   {(id == 7 ? "未冻结" : "击杀")}   {kills[3]} CT     {Math.Ceiling(left)} 秒";
            else if (IsCarnival)
                frame.Phase = recall ? "归位 · 准备爆破" : $"狂欢 · 无限复活   {Math.Ceiling(left)} 秒";
            if (recall) return;
            if (!Timed(id) && !live && left <= 3) frame.Warn(WarningKind.Transition, "即将归位");
            if (!personal || !motion.TryGetValue(viewer.EntityHandle.Raw, out var m)) return;
            frame.Left = Status(viewer);
            if (frame.Left == objective) frame.Left = "";
            switch (id)
            {
                case 3:
                    frame.Traffic(light, nextChange - Now, m.Punished);
                    break;
                case 8: frame.Meter = m.Speed / 750d; break;
                case 11 when m.Controlled: frame.Warn(WarningKind.Control, "连按跳跃挣脱"); break;
                case 14 when m.Expires > Now:
                    frame.Ticket(m.Expires - Now, SkillKey(viewer, 1, "/ticket"));
                    break;
                case 16 when outfits.TryGetValue(viewer.EntityHandle.Raw, out var outfit) && outfit.Active:
                    frame.Meter = IsCarnival ? -1 : 1 - (Now - outfit.Started) / 8;
                    break;
            }
        }
    }
}

internal sealed partial class ArenaRound
{
    internal override void Present(CCSPlayerController p, RouletteFrame frame)
    {
        if (!Active) return;
        int seconds = (int)Math.Ceiling(Math.Max(0, score.Duration - Now));
        var unit = game is 17 or 23 or 41 or 42 ? "积分" : "击杀";
        frame.Phase = $"T {score.Terrorists}   {unit}   {score.Counter} CT     {seconds / 60:00}:{seconds % 60:00}";
        if (!Participant(p) || !lives.TryGetValue(Key(p), out var life)) return;
        frame.Left = Hint(p, life);
        if (game == 27 && warned && gravityAt > Now)
            frame.Warn(WarningKind.Transition, $"重力即将切换为 {nextGravity}");
    }
}

internal sealed partial class MovementRound
{
    internal override void Present(CCSPlayerController player, RouletteFrame frame)
    {
        if (!_lives.TryGetValue(player.PlayerPawn.Raw, out var life)) return;
        var now = context.Time;
        switch (game)
        {
            case 18:
                frame.Left = Hud(player);
                if (life.DuckStarted is { } start) frame.Meter = (now - start) / .8;
                break;
            case 26:
                frame.Left = "P250 牵引";
                frame.Right = "持刀挥出剑气";
                break;
            case 30:
                frame.Left = life.Shape == 1 ? "巨人" : "侏儒";
                frame.Right = $"{8 - now % 8:F1} 秒后变身";
                if (now % 8 >= 6) frame.Warn(WarningKind.Transition, "即将变身");
                break;
            case 31:
                frame.Hunt(_hunting, 6 - now % 6);
                break;
            case 32:
                frame.Ninja(life.Charge.Level);
                break;
            case 39:
                frame.Phase = LavaHint(now);
                if (now % 12 >= 9) frame.Warn(WarningKind.Lethal, "地面即将喷发");
                break;
        }
    }
}

internal sealed partial class BombRound
{
    internal override void Present(CCSPlayerController p, RouletteFrame frame)
    {
        uint key = Key(p);
        if (!_lives.TryGetValue(key, out var life)) return;
        switch (game)
        {
            case 22 when _marks.Get(key) is { } fuse:
                frame.Warn(WarningKind.Lethal, $"自爆   {Math.Max(0, fuse.At + 3 - Now):F1} 秒");
                frame.Left = "只能跑跳";
                frame.Right = "冲向敌人";
                break;
            case 25:
                frame.Phase = Hud(p);
                if (life.FakeUntil > Now) frame.Warn(WarningKind.Notice, "假炸弹 · 引信延长 15 秒");
                if (_armedBomb && Now - _planted >= 45 && p.TeamNum == 2) frame.Warn(WarningKind.Control, "你已暴露");
                break;
            case 29:
                frame.Quiz(_quiz, RandomSkillKeyDirectory.Read(p.SteamID), key, Now);
                break;
            case 34:
                if (Now < 5) frame.Phase = $"{5 - Now:F1} 秒后开始缺氧";
                else frame.Air(life.Oxygen);
                break;
            case 35:
                frame.Left = Hud(p);
                if (_lives.Values.Any(l => l.Revenge == key)) frame.Warn(WarningKind.Control, "复仇者正在追踪你");
                break;
            case 37:
                frame.Turret(life.Turret, Now);
                break;
            case 38:
                frame.Ledger(_marks.Get(key) != null, Math.Max(0, _settlement - Now));
                break;
            case 40:
                frame.Left = Hud(p);
                if (_scanned.GetValueOrDefault(key).Until > Now || _exposed.GetValueOrDefault(key) > Now)
                    frame.Warn(WarningKind.Control, "你已暴露");
                break;
            default:
                frame.Left = Hud(p);
                break;
        }
    }
}

internal sealed partial class ModifierRound
{
    internal override void Present(CCSPlayerController p, RouletteFrame frame)
    {
        if (!_lives.TryGetValue(p.EntityHandle.Raw, out var life)) return;
        foreach (var key in enabled)
        {
            double ready = key switch
            {
                "M04" => life.ChargeReady, "M07" => life.SilenceReady, "W07" => life.BladeReady,
                "T11" => life.RevealReady, "G12" => life.FireReady, "T12" => _snapshot,
                "G07" => _nextKit, "G09" => _nextSmoke, "H13" => _group, "H18" => _pulse,
                _ => 0
            };
            bool spent = key switch
            {
                "H05" => life.Saved, "H14" => life.Escaped, "H07" => _spent.Contains((Key(p), "return")),
                "E05" or "E07" => life.Injected,
                "G13" => _spent.Contains((Key(p), "dummy")), _ => false
            };
            bool active = key switch
            {
                "H05" => life.Saved && life.Immune > Now, "H14" => life.Sprint > Now,
                "H10" => life.Shield is { Taken: >= 65 } s && s.Until > Now,
                "M07" => life.Silent > Now, "G12" => life.Acceleration > Now,
                "E05" => life.Temporary > 0, "E07" => life.Immune > Now,
                "H08" => context.Remaining <= 15, "T11" => life.Revealed > Now,
                "H01" => life.CupUntil > Now, _ => false
            };
            if (active) frame.Badges[key] = new("Triggered");
            else if (spent) frame.Badges[key] = new("Spent", "／");
            else if (ready > Now) frame.Badges[key] = new("Cooling", Math.Ceiling(ready - Now).ToString("0"));
            else if (key is "H05" or "H07" or "H14" or "W07" or "M04") frame.Badges[key] = new("Ready");
        }
        if (life.Revealed > Now) frame.Warn(WarningKind.Control, "开枪暴露");
        if (Has("H18") && _drain && _pulse - Now <= 1) frame.Warn(WarningKind.Lethal, "即将扣除 25% 生命");
        if (Has("T12") && _snapshot - Now <= 2) frame.Warn(WarningKind.Transition, "即将扫描残影");
        if (frame.Right == "") frame.Right = Hud(p);
    }
}
