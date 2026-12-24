using CaorenCup.Contracts;

namespace CaorenCup.Gamemodes.Chaos;

internal sealed class ChaosAwards
{
    private sealed class Total
    {
        internal string Name = "";
        internal int Team, Stars, Behind, Clutches, Best, Bomb, TimedKills, Assists, Carnival, Fast,
            Special, NonGun, First, Deaths;
        internal double Healing, Environment, Controlled, Air;
        internal readonly HashSet<int> Games = [], Wins = [], Achievements = [];
        internal readonly HashSet<string> Methods = [];
        internal readonly Dictionary<string, int> Killers = [];
        internal bool Rare;
    }

    private readonly Dictionary<string, Total> _all = [];
    private int _through;

    internal static bool SideChanged(int played, int limit, int overtime)
    {
        if (limit < 2 || played < limit / 2) return false;
        if (played < limit || overtime < 2) return true;
        int extra = played - limit;
        int switches = 1 + extra / overtime + (extra % overtime >= overtime / 2 ? 1 : 0);
        return switches % 2 != 0;
    }

    internal static int Logical(int side, bool swapped) => swapped && side is 2 or 3 ? 5 - side : side;

    internal void Record(int number, int winner, bool swapped, int trailing, string star,
        ChaosEvidence round, IReadOnlyList<Moment> hidden)
    {
        if (number <= _through) return;
        _through = number;
        int first = round.Players.Values.Select(x => x.Net).DefaultIfEmpty().Max();
        foreach (var (id, line) in round.Players)
        {
            if (!_all.TryGetValue(id, out var t)) _all[id] = t = new();
            t.Name = line.Name;
            t.Team = Logical(line.Team, swapped);
            if (line.Team == winner) t.Wins.Add(round.Game);
            if (id == star)
            {
                t.Stars++;
                if (trailing == t.Team) t.Behind++;
            }
            if (round.Win == "bomb")
            {
                if (line["clutch"] > 0 && winner == line.Team)
                {
                    t.Clutches++;
                    t.Best = Math.Max(t.Best, (int)line["clutch"]);
                }
                t.Bomb += (int)(line["plant"] + 2 * line["defuse"] + line["exploded"] + line["lastSecond"]);
            }
            if (round.Win == "kills") t.TimedKills += line.Kills;
            if (round.Win == "points" && first > 0 && first == line.Net) t.First++;
            t.Assists += line.Assists;
            t.Carnival += line.CarnivalKills;
            if (line.Kills > 0) t.Games.Add(round.Game);
            if (line["firstKill"] is > 0 and <= 10) t.Fast++;
            t.Special += (int)line["special"];
            t.Methods.UnionWith(line.Methods);
            t.NonGun += (int)line["nonGun"];
            t.Healing += line["healing"];
            t.Environment += line.EnvironmentTotal;
            t.Controlled += line.ControlsTotal;
            t.Air += line.AirTotal;
            t.Deaths += line.Deaths;
            foreach (var (opponent, count) in line.Killers)
                t.Killers[opponent] = t.Killers.GetValueOrDefault(opponent) + count;
            t.Achievements.UnionWith(line.Achievements);
            t.Rare |= hidden.Any(m => m.Actor == id && m.Priority == 4 && m.Hidden);
        }
    }

    internal IEnumerable<HonorOffer> Candidates(int winner, Func<string, int> featured)
    {
        var result = new List<HonorOffer>();
        foreach (var (id, t) in _all)
        {
            void Offer(int number, string title, double value, string reason, double min = 1)
            {
                if (value < min) return;
                int category = number <= 8 ? 1 : number <= 15 ? 2 : number <= 22 ? 3 : 4;
                result.Add(new(number, title, category, id, value, 0, reason, Shared: category == 4));
            }
            Offer(1, "轮盘之王", t.Stars, $"获得 {t.Stars} 次回合之星", 3);
            Offer(3, "孤胆英雄", t.Clutches, $"赢下 {t.Clutches} 次残局", 2);
            Offer(4, "爆破专家", t.Bomb, $"获得 {t.Bomb} 点爆破积分", 5);
            Offer(5, "战争机器", t.TimedKills, $"团队击杀玩法累计 {t.TimedKills} 杀", 20);
            Offer(6, "最佳绿叶", t.Assists, $"累计 {t.Assists} 次有效助攻", 10);
            Offer(7, "狂欢之王", t.Carnival, $"狂欢阶段累计 {t.Carnival} 杀", 15);
            Offer(8, "定海神针", t.Behind, $"落后时获得 {t.Behind} 次回合之星", 2);
            Offer(9, "适者生存", t.Games.Count, $"在 {t.Games.Count} 种不同玩法中击杀敌人");
            Offer(11, "无师自通", t.Fast, $"{t.Fast} 回合开战十秒内完成击杀");
            if (t.Methods.Count >= 3)
                Offer(12, "特种作战", t.Special, $"用 {t.Methods.Count} 种特殊机制击杀 {t.Special} 人", 8);
            Offer(13, "不讲武德", t.NonGun, $"非枪械击杀 {t.NonGun} 人");
            Offer(14, "目标明确", t.First, $"团队积分贡献第一 {t.First} 回合");
            Offer(15, "战地神医", t.Healing, $"为队友恢复 {t.Healing} 点生命");
            int count = featured(id);
            Offer(16, "名场面制造机", count, $"成为 {count} 次播报主角", 3);
            Offer(17, "地心引力受害者", t.Environment, $"承受 {t.Environment} 点环境伤害", 300);
            Offer(18, "身不由己", t.Controlled, $"被敌人控制或强制位移 {t.Controlled} 次", 15);
            Offer(21, "空中飞人", t.Air, $"特殊滞空 {t.Air:F1} 秒", 60);
            var rival = t.Killers.OrderByDescending(pair => pair.Value).FirstOrDefault();
            if (rival.Value >= 8 && rival.Value * 5 >= t.Deaths * 2)
                Offer(22, "指定受害者", rival.Value, $"被 {_all[rival.Key].Name} 击杀 {rival.Value} 次");
            if (t.Achievements.Contains(23)) Offer(23, "学术委员会主席", 1, "连续三次抢答第一、考赢终考并取胜");
            if (t.Achievements.Contains(24)) Offer(24, "不死鸟", 1, "自爆直接引燃至少三名敌人并取胜");
            if (t.Achievements.Contains(25)) Offer(25, "三好学生", 1, "遵守三次完整红灯，全程存活并完成三杀获胜");
            if (t.Achievements.Contains(26)) Offer(26, "物理学不存在了", 1, "同一道金色剑气三杀，第三次反弹仍有击杀");
            if (t.Achievements.Contains(27)) Offer(27, "朕即国家", 1, "一次任期内弑君三次，保住王位并取胜");
            if (t.Achievements.Contains(28)) Offer(28, "死神的KPI", 1, "三次自救，末秒逃生，存活并取胜");
            if (t.Team == winner && t.Stars >= 5 && t.Wins.Count >= 5 && t.Rare && t.Best >= 3)
                Offer(30, "规则之外", 1, "五星、五种玩法取胜、S 级隐藏事件、1v3 翻盘并赢得整场");
        }
        return result;
    }
}
