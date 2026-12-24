using CaorenCup.Contracts;

namespace CaorenCup.Gamemodes.Random;

internal static class RandomMoments
{
    // A second wording is not a second draw ticket. Only real round deltas enter this table.
    internal sealed record Cue(string Stat, int At, int Priority, string Title, string Description);
    internal static readonly Cue[] Rules =
    [
        new("oneHpSpree", 3, 4, "一滴也够", "只剩一滴血，连拿 # 杀。"),
        new("clutchSize", 3, 4, "人少好办事", "独自翻了 1 对 # 的残局。"),
        new("reviveClutch", 1, 4, "加时上班", "复活归来，独自赢下至少一打三的残局。"),
        new("halfAliveWin", 1, 4, "不能再省了", "生命上限已经折到 1，居然活着赢了。"),
        new("chickenClutch", 1, 4, "人在做，鸡在看", "先行下班，留下鸡群完成最后一杀并赢下回合。"),
        new("holeDelivery", 1, 4, "黑洞快递", "把敌方黑洞送回他们自己队里，签收成功。"),
        new("savedRevivedAlive", 1, 4, "三条命", "用过免死，又成功复活，最后还站着。"),
        new("allRounder", 1, 4, "四门全优", "用枪、刀、手投道具和卡牌各解决一名不同的敌人并获胜。"),
        new("noGunWin", 3, 4, "枪械免修", "零枪伤，解决 # 名不同的敌人并获胜。"),
        new("tripleGold", 1, 4, "橱窗全金", "手动刷新三张新金卡，保底没有出手。"),
        new("landingPeak", 2, 3, "高空抛人", "一次重落地带走 # 人，楼下没贴告示。"),
        new("chickenPeak", 3, 3, "鸡不可失", "一批鸡拿了 # 杀，饲料钱回本了。"),
        new("posthumous", 2, 3, "远程办公", "阵亡后又收下 # 个击杀。"),
        new("spree", 5, 3, "连号窗口", "一条命拿了 # 杀，队伍还在排队。"),
        new("holePeak", 3, 3, "谢绝靠近", "一颗黑洞吞下 # 名敌人。"),
        new("knifeKills", 3, 3, "不用换弹", "用刀送走 # 人，弹药零消耗。"),
        new("reviveKills", 3, 3, "续集更好看", "第二条命拿下 # 杀。"),
        new("lowKills", 2, 3, "血条隐身", "真正濒死时完成 # 次反杀。"),
        new("ramKills", 2, 3, "禁止掉头", "用冲撞解决了 # 名敌人。"),
        new("airSniper", 2, 3, "空中签名", "在空中用狙击枪拿下 # 杀。"),
        new("ninjaKills", 2, 3, "背后有人", "从隐身中出手拿下 # 杀。"),
        new("ghostRevenge", 1, 3, "拒收遗产", "自己的死亡遗产找到了击杀者。"),
        new("mutualKill", 1, 3, "同一班车", "阵亡不到一眨眼，又带走了击杀者。"),
        new("lastDefuse", 1, 3, "压线交卷", "最后一秒才把炸弹拆完。"),
        new("headKills", 3, 2, "只看眉心", "本轮 # 次枪械爆头击杀。"),
        new("legKills", 2, 2, "膝盖告急", "瞄准下三路拿了 # 杀。"),
        new("healTeam", 600, 2, "移动医院", "给队友补回 # 点实际生命。"),
        new("healSelf", 300, 2, "自助续杯", "给自己回了 # 点血。"),
        new("healedCritical", 3, 2, "急诊不打烊", "救治濒危队友 # 次。"),
        new("shield", 120, 2, "防弹账单", "用充能护盾实际吸收 # 点伤害。"),
        new("mitigated", 200, 2, "打个折", "省掉了 # 点伤害。"),
        new("heThrows", 15, 2, "批发起送", "亲手投出了 # 枚高爆。"),
        new("fireDamage", 200, 2, "炭火直送", "用火烤掉了 # 点生命。"),
        new("smokeDamage", 150, 2, "空气欠费", "毒烟带走 # 点生命。"),
        new("bleedDamage", 100, 2, "创可贴缺货", "让对手流掉 # 点血。"),
        new("drain", 100, 2, "以战养战", "实际吸回 # 点生命。"),
        new("supplyTeam", 6, 2, "后勤主任", "给队友补了 # 份物资。"),
        new("scannedDistinct", 4, 2, "全家福", "扫描到 # 名不同的敌人。"),
        new("flashAssists", 2, 2, "全靠打光", "用闪光配合队友拿到 # 次助攻。"),
        new("fastKills", 2, 2, "测速超标", "高速移动时完成 # 次击杀。"),
        new("partnerKills", 2, 2, "搭档营业", "与搭档协作拿到 # 次关联击杀。"),
        new("assist", 4, 2, "幕后导演", "一轮送出 # 个助攻。"),
        new("honorDamage", 800, 2, "有效输出", "扣除特殊高血量影响后，仍有 # 点荣誉伤害。"),
        new("tankLife", 500, 2, "生命周转", "一条命损失 # 点生命后仍然站着。"),
        new("scratch", 10, 1, "耐心门诊", "对同一目标的有效刮痧达到 # 次。"),
        new("nearMiss", 15, 1, "描边教学", "连续 # 发子弹都与敌人擦肩而过。"),
        new("forced", 4, 1, "被动出行", "被敌方搬动了 # 次。"),
        new("reroll", 5, 1, "货比五家", "一回合翻了 # 次商店。"),
        new("exchange", 3, 1, "汇率研究员", "完成了 # 次现金换券。"),
        new("goldBuy", 2, 2, "全款提金", "本轮真正留下了 # 次金卡交易。"),
        new("baseUpgrade", 4, 1, "基本功", "本轮点了 # 次基础强化。"),
        new("goldDraw", 4, 2, "好运常客", "不靠保底看见了 # 个新金色卡位。")
    ];

    public static IEnumerable<Moment> Select(RandomMatch match, IReadOnlyList<MatchLine> players, int logicalWinner)
    {
        foreach (var p in players)
        {
            long Get(string stat) => match.Stat(p.Id, stat);
            Moment Say(string key, int tier, string title, string line, double rank) =>
                new("rb." + key, p.Id, $"{title} ｜ {p.Name}{line}", tier, Rank: rank);
            foreach (var cue in Rules)
            {
                var amount = Get(cue.Stat);
                if (amount < cue.At) continue;
                yield return Say(cue.Stat, cue.Priority, cue.Title, cue.Description.Replace("#", amount.ToString()),
                    (double)amount / cue.At);
            }

            foreach (var (key, max, title, phrase) in Timed)
            {
                var elapsed = Get(key);
                if (elapsed > 0 && elapsed <= max)
                    yield return Say(key, 1, title, $"{phrase}仅用了 {elapsed / 1000d:0.00} 秒。", (double)max / elapsed);
            }
            if (Get("blindMs") >= 10000)
                yield return Say("blind", 1, "白色假期", $"看了 {Get("blindMs") / 1000d:0.0} 秒白屏。", Get("blindMs") / 10000d);
            if (Get("flightMs") >= 15000)
                yield return Say("flight", 2, "拒绝落地", $"用强化在空中待了 {Get("flightMs") / 1000d:0.0} 秒。", Get("flightMs") / 15000d);
            if (p.Kills == 0 && logicalWinner is 2 or 3 && p.Team != logicalWinner && Get("emptyDamage") >= 400)
                yield return Say("empty", 2, "白忙活了", $"打了 {Get("emptyDamage")} 伤害，击杀栏还是空的。", Get("emptyDamage") / 400d);
            if (Get("chickenKills") >= 2 && Get("chickenKills") > Get("directKills"))
                yield return Say("manager", 2, "管理有方", $"亲手拿了 {Get("directKills")} 杀，鸡群拿了 {Get("chickenKills")} 杀。",
                    Get("chickenKills") - Get("directKills"));
            if (Get("wagerTotal") > 0 && Get("wagerWon") == 0 && p.Deaths > 0)
                yield return Say("wager", 1, "赞助到位", "的悬赏被对手领走了。", 1);
        }
    }

    internal static readonly (string Key, int LimitMs, string Title, string Copy)[] Timed =
    [
        ("pearlDeathMs", 1000, "千里送人头", "从传送落地到阵亡"),
        ("reviveDeathMs", 3000, "再死一回", "从复活到再度阵亡"),
        ("overdriveDeathMs", 2000, "光速下班", "从打开超载到下班"),
        ("firstKillMs", 5000, "光速开张", "从开打到个人首杀")
    ];
}
