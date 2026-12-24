using CaorenCup.Contracts;
using CounterStrikeSharp.API.Core;

namespace CaorenCup.Gamemodes.Chaos;

internal readonly record struct DamageOrigin(string Kind, int Wave = 0, int Bounce = 0, bool Gold = false,
    bool Oxygen = false, string Original = "");

internal sealed partial class ChaosEvidence
{
    private readonly Dictionary<(int Number, string Actor), Moment> _hidden = [];
    private readonly Dictionary<(string Actor, int Wave), HashSet<string>> _gold = [];
    private readonly HashSet<(string Actor, int Wave)> _third = [];
    private readonly Dictionary<string, HashSet<string>> _smoke = [], _rescued = [];
    private readonly Dictionary<string, (string Attacker, double Until)> _immune = [];
    private readonly Dictionary<(string From, string Target), double> _pull = [];
    private readonly Dictionary<string, (double End, int Count)> _hover = [];
    private readonly HashSet<(string Killer, string Victim)> _revenge = [];
    private readonly Dictionary<int, Queue<double>> _succession = [];
    private readonly Dictionary<int, ChaosLine> _king = [];
    private readonly Dictionary<string, (string Root, int Depth)> _chain = [];
    private readonly Dictionary<string, HashSet<string>> _members = [];
    private readonly Dictionary<string, int> _depth = [];
    private ChaosLine? _exam;

    internal void Hidden(int number, ChaosLine? actor, string text, double rank = 0)
    {
        var id = (number, actor?.Id ?? "");
        int priority = number is 7 or 8 or 9 or 12 or 13 or 14 ? 3 : 4;
        if (_hidden.TryGetValue(id, out var previous) && previous.Rank >= rank) return;
        _hidden[id] = new($"chaos.hidden.{number:00}", id.Item2, text, priority, true, rank);
    }

    internal void Save(ChaosLine who, double left)
    {
        who.Add("selfSave");
        if (left is > 0 and <= 1) who.Add("lastSave");
        if (left is > 0 and < .2)
            Hidden(1, who, $"死刑立即撤销：{who.Name} 在最后 {left:0.000} 秒施印自救。", 1 - left);
    }

    internal void StrikeKill(ChaosLine striker, ChaosLine target, string owner, bool extreme)
    {
        striker.Special("拍击手雷");
        if (extreme && target.Id == owner && target.Team != striker.Team)
            Hidden(2, striker, $"拒收退回：{striker.Name} 将最后半秒的手雷扣回给了 {target.Name}。");
    }

    internal void LastStand(ChaosLine player, string enemy, bool gold, double until)
    {
        if (gold && Modifiers.Contains("H05")) _immune[player.Id] = (enemy, until);
    }

    private static HashSet<string> SetFor<TKey>(Dictionary<TKey, HashSet<string>> sets, TKey key) where TKey : notnull
    {
        if (!sets.TryGetValue(key, out var set)) sets[key] = set = [];
        return set;
    }

    internal void BladeKill(ChaosLine actor, ChaosLine dead, DamageOrigin origin)
    {
        actor.Add("bladeKills");
        if (Game is 26 or 32) actor.Special("剑气");
        if (origin.Bounce > 0) actor.Add("bounceKills");
        if (Game == 32 && origin.Gold)
        {
            var key = (actor.Id, origin.Wave);
            int count = SetFor(_gold, key).Count;
            if (_gold[key].Add(dead.Id)) count++;
            if (origin.Bounce == 3)
            {
                _third.Add(key);
                Hidden(3, actor, $"几何学圣体：{actor.Name} 的同一道金色剑气反弹三次后仍击杀了 {dead.Name}。", count);
            }
            if (count >= 3 && _third.Contains(key)) actor.Achievements.Add(26);
        }
        if (Game == 32 && _immune.TryGetValue(actor.Id, out var rescue) &&
            rescue.Attacker == dead.Id && Time < rescue.Until)
            Hidden(11, actor, $"金身反杀：{actor.Name} 挡下金色剑气后，趁无敌还在反杀了 {dead.Name}。");
        if (Game == 34 && Modifiers.Contains("W07") && origin.Oxygen)
        {
            var victims = SetFor(_smoke, actor.Id);
            victims.Add(dead.Id);
            if (victims.Count >= 3)
                Hidden(13, actor, $"氧气剑法：{actor.Name} 从氧气烟中发出的剑气斩杀了 {victims.Count} 人。", victims.Count);
        }
    }

    internal void Ice(ChaosLine actor, ChaosLine target, bool rescue, bool last)
    {
        if (!rescue)
        {
            actor.Add("freeze");
            target.Add("controlled");
            _rescued.Remove(target.Id);
            return;
        }
        actor.Add("rescue");
        if (last) _rescued[actor.Id] = [];
        if (!_rescued.TryGetValue(actor.Id, out var allies)) return;
        allies.Add(target.Id);
        actor["savedTeam"] = Math.Max(actor["savedTeam"], allies.Count);
    }

    internal void Exam(ChaosLine who, double original)
    {
        _exam = who;
        _originalFuse = original;
        who.Add("exam");
    }
    internal void LateDefuse(double late)
    {
        if (_exam is { Team: 3 } ct && late > 0)
            Hidden(5, ct, $"时间真的就是金钱：{ct.Name} 赢下终考，队伍在原定爆炸时间后 {late:0.0} 秒完成拆包。", late);
    }
    internal void EarlyExplosion()
    {
        if (_exam is { Team: 2 } t && _defusing && Time < _originalFuse)
            Hidden(5, t, $"高等教育改变命运：{t.Name} 用一道题缩短引信，CT 还在拆包时炸弹已经爆炸。");
    }

    internal void Revenge(ChaosLine actor, ChaosLine victim)
    {
        actor.Add("revenge");
        if (_revenge.Contains((victim.Id, actor.Id)))
            Hidden(6, actor, $"冤冤相报何时了：{actor.Name} 和 {victim.Name} 先后向彼此复仇成功。");
        _revenge.Add((actor.Id, victim.Id));
    }

    internal void Pulled(ChaosLine actor, ChaosLine victim)
    {
        actor.Add("pulls");
        if (actor.Team == victim.Team) return;
        victim.Add("controlled");
        _pull[(actor.Id, victim.Id)] = Time;
    }

    internal void KnifeKill(ChaosLine killer, ChaosLine victim)
    {
        if (_pull.Remove((victim.Id, killer.Id), out double at) && Time >= at && Time - at <= 1)
            Hidden(7, victim, $"没有中间商赚差价：{victim.Name} 把 {killer.Name} 拉过来，挨了一刀。", 1 - (Time - at));
    }

    internal void Crown(ChaosLine king)
    {
        _king[king.Team] = king;
        king["crowned"] = Time;
        king["successor"] = _succession.ContainsKey(king.Team) ? 1 : 0;
        king["reignKills"] = 0;
    }

    internal void Regicide(ChaosLine dead, ChaosLine? killer, bool royal)
    {
        _king.Remove(dead.Team);
        if (!_succession.TryGetValue(dead.Team, out var queue)) _succession[dead.Team] = queue = new();
        if (killer == null || dead.Team == killer.Team) { queue.Clear(); return; }
        killer.Add("kingKills");
        if (royal) killer.Add("reignKills");
        double tenure = Time - dead["crowned"];
        if (dead["successor"] > 0 && tenure is >= 0 and <= 2)
            Hidden(9, dead, $"皇位还没坐热：{dead.Name} 登基 {tenure:0.00} 秒便被击杀。", 2 - tenure);
        while (queue.TryPeek(out double at) && Time - at > 5) queue.Dequeue();
        queue.Enqueue(Time);
        if (queue.Count >= 3)
        {
            foreach (var key in _hidden.Keys.Where(k => k.Number == 9).ToArray()) _hidden.Remove(key);
            Hidden(9, null, "王朝末年：同一支队伍五秒内失去了三任国王。", 10);
        }
    }

    internal void Hover(ChaosLine actor, double end)
    {
        if (end <= 0) _hover.Remove(actor.Id);
        else _hover[actor.Id] = (end, 0);
    }

    internal void HoverKill(ChaosLine actor)
    {
        if (Game != 1 || !Modifiers.Contains("M14") || !_hover.TryGetValue(actor.Id, out var h) || Time >= h.End) return;
        _hover[actor.Id] = (h.End, ++h.Count);
        if (h.Count >= 2) Hidden(12, actor, $"合法外挂：{actor.Name} 一次空中急刹狙杀 {h.Count} 人。", h.Count);
    }

    internal void Retaliation(ChaosLine actor, ChaosLine victim, string original)
    {
        if (Game == 28 && Modifiers.Contains("H06") && original == victim.Id)
            Hidden(14, actor, $"人去世了，业务还在继续：{actor.Name} 被 {victim.Name} 电倒，死后礼花却完成了反杀。");
    }

    internal void Chain(ChaosLine source, ChaosLine victim)
    {
        if (source == victim || _chain.ContainsKey(victim.Id)) return;
        var origin = _chain.GetValueOrDefault(source.Id, (source.Id, 0));
        _chain[source.Id] = origin;
        _chain[victim.Id] = (origin.Item1, origin.Item2 + 1);
        var involved = SetFor(_members, origin.Item1);
        involved.Add(source.Id);
        involved.Add(victim.Id);
        _depth[origin.Item1] = Math.Max(_depth.GetValueOrDefault(origin.Item1), origin.Item2 + 1);
        source.Add("chain");
        source.Special("人体烟花");
    }

    internal IReadOnlyList<Moment> Secrets(int winner)
    {
        foreach (var p in Players.Values)
        {
            bool won = winner == p.Team;
            if (Game == 7 && won && p["savedTeam"] >= 3)
                Hidden(4, p, $"医学界的奇迹：{p.Name} 独自救回了 {p["savedTeam"]} 名不同队友，最终获胜。", p["savedTeam"]);
            if (Game == 21)
                foreach (var (id, amount) in p.Healed)
                    if (amount >= 300 && amount >= p["healing"] * .9 && Players.TryGetValue(id, out var ally) && ally.Kills >= 3)
                        Hidden(8, p, $"精准扶贫：{p.Name} 给 {ally.Name} 治疗了 {amount} 点，换来 {ally.Kills} 次击杀。", amount);
            if (Game == 25 && p.Team == 3 && p["fake"] == 2 && p["defuse"] > 0 && p["plantDuration"] > 60)
                Hidden(10, p, $"企业级理解：{p.Name} 连拆两个假包，又用多出来的时间拆了真包。");
            if (!won) continue;
            if (Game == 29 && p["quizStreak"] >= 3 && p["exam"] > 0) p.Achievements.Add(23);
            if (Game == 22 && p["chain"] >= 3) p.Achievements.Add(24);
            if (Game == 3 && p.JoinedAtStart && p.Alive && p.Deaths == 0 && p["lights"] >= 3 && p["red"] == 0 && p.Kills >= 3)
                p.Achievements.Add(25);
            if (Game == 41 && _king.GetValueOrDefault(p.Team) == p && p.Alive && p["reignKills"] >= 3)
                p.Achievements.Add(27);
            if (Game == 38 && p.Alive && p["selfSave"] >= 3 && p["lastSave"] > 0) p.Achievements.Add(28);
        }
        foreach (var (root, involved) in _members)
        {
            if (involved.Count < 5 || _depth[root] < 2) continue;
            bool all = involved.Count == Players.Count && Players.Values.All(p => !p.Alive && p.Deaths > 0);
            Hidden(15, Players[root], all ? "辞旧迎新：全体参赛者被同一条烟花链串起，无人生还。" :
                $"一挂鞭炮：{Players[root].Name} 引爆的烟花链卷入了 {involved.Count} 人。", 1000 + involved.Count);
        }
        return _hidden.Values.ToArray();
    }
}
