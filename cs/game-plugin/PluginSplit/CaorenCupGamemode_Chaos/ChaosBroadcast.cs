using CaorenCup.Contracts;

namespace CaorenCup.Gamemodes.Chaos;

internal static class ChaosBroadcast
{
    internal sealed record Cue(string Stat, double At, int Priority, string Copy);

    internal static readonly Cue[][] Games =
    [
        // F01
        [new("airKills", 3, 3, "空中值班，离地拿下#杀"), new("headshots", 4, 2, "鸟狙点名，爆头#次"), new("airTime", 25, 1, "飞行时长#秒，工资按天算")],
        // F02
        [new("throws", 10, 2, "一个人办了一场#枚道具的展览"), new("grenade", 2, 3, "用投掷物带走#人"), new("carnival.throws", 15, 1, "狂欢阶段就投出了#件道具")],
        // F03
        [new("red", 2, 1, "正式开打后闯了#次红灯"), new("lights", 5, 1, "经历了#次红灯检查"), new("carnival.red", 3, 2, "狂欢阶段违章#次，驾照危矣")],
        // F04
        [new("kills", 4, 2, "在快进模式里拿了#杀"), new("shots", 180, 1, "加速倾泻#发子弹"), new("carnivalKills", 5, 1, "狂欢刚开，已记下#个击杀")],
        // F05
        [new("knife", 2, 3, "用匕首夺走#条命"), new("headshots", 3, 2, "高低错落也能爆头#次"), new("carnivalKills", 6, 2, "在狂欢阶段拿下#杀，不问身高")],
        // F06
        [new("blindKills", 1, 3, "摸黑完成#次击杀"), new("carnival.blindKills", 2, 2, "狂欢停电期间收获#杀"), new("knife", 2, 2, "贴身解决#名对手，省下电费")],
        // F07
        [new("freeze", 3, 2, "亲手把#人送进冷库"), new("rescue", 3, 2, "为队友解冻#次"), new("assists", 2, 1, "协助装箱#次")],
        // F08
        [new("ramKills", 2, 3, "撞出#次击杀，请出示驾照"), new("controlled", 3, 1, "被迫改变路线#次"), new("carnivalKills", 6, 2, "试车期间拿了#杀")],
        // F09
        [new("streak", 5, 3, "回溯也没打断#杀连击"), new("kills", 8, 2, "网络波动中拿到#杀"), new("respawns", 7, 1, "刷新了#次人生")],
        // F10
        [new("knife", 3, 3, "跟上节拍，拿了#次刀杀"), new("kills", 7, 2, "在变速中拿到#个击杀"), new("headshots", 4, 2, "变速不变准，爆头#次")],
        // F11
        [new("control", 2, 3, "靠眼神控制敌人#次"), new("controlled", 2, 1, "被控制#次，不敢对视了"), new("carnival.control", 3, 2, "狂欢时盯住了#名对手")],
        // F12
        [new("special", 3, 3, "用下劈收掉#人"), new("airTime", 30, 2, "这回合有#秒没着地"), new("airTargets", 3, 2, "击落了#名空中对手")],
        // F13
        [new("controlled", 3, 1, "体验了#次身不由己"), new("airTargets", 2, 2, "接住了#名飞起来的敌人"), new("carnival.controlled", 4, 1, "狂欢被弹起或推走#次")],
        // F14
        [new("ticket", 1, 2, "成功检票#次"), new("carnival.ticket", 2, 2, "狂欢坐了#次传送专线"), new("throws", 5, 1, "本轮投出#件道具，票根请留好")],
        // F15
        [new("blocks", 300, 2, "挡板拦下了#点敌方伤害"), new("boards", 2, 1, "成功施工#次"), new("carnival.blocks", 400, 2, "狂欢挡板吸收#点伤害")],
        // F16
        [new("cloakTime", 6, 2, "正式交战隐身#秒，钱包瘦了"), new("carnival.cloakTime", 12, 2, "趁免费体验了#秒隐身"), new("knife", 2, 3, "在隐身局里拿了#次刀杀")],
        // F17
        [new("airKills", 4, 2, "月球开火，空中拿下#杀"), new("net", 10, 3, "给队伍送上#分月球积分"), new("airTargets", 4, 2, "击落#名低重力飞行员")],
        // F18
        [new("legHits", 6, 2, "给膝盖做了#次检查"), new("airTime", 8, 1, "脚离地#秒，小心落地"), new("knife", 1, 3, "近身收下#次刀杀")],
        // F19
        [new("wallHits", 4, 1, "和墙面亲密接触#次"), new("environment", 45, 2, "本轮为环境损失了#点血"), new("kills", 6, 2, "靠后坐力滑出#个击杀")],
        // F20
        [new("throws", 4, 1, "烟火齐全，扔了#件道具"), new("damage", 300, 2, "消防现场送出#点有效伤害"), new("clutch", 2, 3, "火场独自翻了1对#的残局")],
        // F21
        [new("healing", 200, 2, "实际为队友恢复#点生命"), new("assists", 3, 2, "交了#份助攻病历"), new("shots", 150, 1, "一轮开出#发处方")],
        // F22
        [new("chain", 2, 3, "自爆连带点燃#人"), new("special", 2, 2, "贡献#次烟花专属击杀"), new("damage", 300, 2, "烟花秀总共送出#点伤害")],
        // F23
        [new("throws", 15, 1, "亲手投出#枚诱饵"), new("net", 7, 2, "散花拿到#分"), new("airTime", 25, 2, "用#秒完成空中投递")],
        // F24
        [new("kills", 3, 2, "一轮拿到#次续杯机会"), new("clutch", 2, 3, "在失血中赢下1对#"), new("headshots", 3, 2, "爆头#次，补给很及时")],
        // F25
        [new("fake", 2, 2, "亲手排完#个假包"), new("lastSecond", 1, 3, "压着末秒拆完真包"), new("plantDuration", 65, 3, "在安包#秒后才拆掉真包")],
        // F26
        [new("pulls", 4, 2, "拉来#位乘客，先上车后补票"), new("bladeKills", 2, 3, "用飞行剑气拿了#杀"), new("knife", 2, 2, "拉扯局贴身拿下#次刀杀")],
        // F27
        [new("airTime", 40, 2, "滞空#秒，暂时不归地面管"), new("airKills", 4, 2, "重力变来变去，空中照拿#杀"), new("controlled", 5, 1, "被动搭乘#次升降梯")],
        // F28
        [new("lightning", 2, 3, "连锁闪电拿到#次击杀"), new("streak", 5, 3, "一条命连电#人"), new("respawns", 8, 1, "换了#次电池")],
        // F29
        [new("quizFirst", 3, 3, "抢到#次第一，准备保送"), new("wrong", 3, 1, "答错#道题，进步空间很大"), new("correct", 4, 2, "答对#道题，卷子可以收了")],
        // F30
        [new("headshots", 3, 2, "瞄准高度反复变，仍爆头#次"), new("knife", 2, 2, "身高不是距离，拿了#次刀杀"), new("damage", 450, 2, "在大小切换间打出#点有效伤害")],
        // F31
        [new("huntKills", 2, 3, "猎杀期间拿下#次击杀"), new("knife", 1, 2, "在侦察与猎杀之间完成#次刀杀"), new("headshots", 3, 3, "猎场爆头#次")],
        // F32
        [new("bounceKills", 1, 3, "借墙反弹拿下#次剑气击杀"), new("bladeKills", 4, 2, "发射剑气拿到#杀"), new("blade", 25, 1, "挥出#道剑气，墙面有话要说")],
        // F33
        [new("kills", 8, 2, "贡献#次换枪局击杀"), new("headshots", 5, 3, "武器换不停，照样爆头#次"), new("knife", 2, 2, "拒绝枪械焦虑，刀杀#次")],
        // F34
        [new("smokeTime", 20, 1, "在有效烟雾里呼吸了#秒"), new("throws", 8, 2, "投出#件道具，空调开足了"), new("clutch", 2, 3, "缺氧环境拿下1对#")],
        // F35
        [new("revenge", 1, 2, "复活后亲手报仇#次"), new("kills", 5, 3, "复仇局拿了#杀，欠条有点多"), new("deaths", 2, 1, "本轮出局了#次")],
        // F36
        [new("slaps", 6, 2, "挥刀拍雷#次，球拍保存完好"), new("extreme", 2, 3, "完成#次末秒极限拍击"), new("grenade", 4, 2, "用手雷送走#人")],
        // F37
        [new("overheat", 2, 1, "炮台过热#次，记得停火散热"), new("shots", 180, 2, "自带火力网，射出#发子弹"), new("headshots", 3, 3, "炮台局爆头#次")],
        // F38
        [new("marks", 3, 2, "在账簿上添了#笔死亡印记"), new("selfSave", 2, 3, "给自己撤销了#次死亡判决"), new("lastSave", 1, 3, "在末秒完成自救")],
        // F39
        [new("environment", 60, 1, "从地面领到#点环境伤害"), new("airTime", 12, 2, "空中躲了#秒，鞋底保住了"), new("airTargets", 2, 2, "击落#位怕烫的对手")],
        // F40
        [new("scans", 3, 2, "完成#次扫描，双方都看清了"), new("assists", 3, 2, "侦察局送上#次助攻"), new("headshots", 3, 3, "雷达休假，照样爆头#次")],
        // F41
        [new("kingKills", 2, 3, "送走了#位国王"), new("reignKills", 2, 4, "亲自弑君#次"), new("net", 5, 3, "为王朝赢得#分")],
        // F42
        [new("misses", 4, 1, "交了#次失误学费"), new("headshots", 5, 3, "打出#次爆头击杀"), new("net", 6, 3, "单人净得#分")],
    ];

    internal static readonly Cue[] Totals =
    [
        new("kills", 30, 2, "双方一共拿了#杀，计分员申请加班。"),
        new("deaths", 40, 2, "正式开打后共阵亡#次。"),
        new("headshots", 14, 2, "全场爆头#次，头盔采购量大涨。"),
        new("grenade", 5, 3, "投掷物合计带走#人。"),
        new("airKills", 10, 2, "有#次击杀在空中完成。"),
        new("knife", 8, 3, "全场拿下#次刀杀，磨刀石卖光了。"),
        new("shots", 800, 1, "一轮开了#枪，弹壳请分类回收。"),
        new("damage", 5000, 2, "本轮实际打掉#点敌方生命。"),
        new("throws", 35, 2, "空中交通繁忙，全场投掷#次。"),
        new("respawns", 25, 2, "本轮复活#次，出生点排起长队。"),
        new("freeze", 7, 2, "冷库累计收货#次。"),
        new("rescue", 5, 3, "全场解冻#次，医护人员辛苦了。"),
        new("healing", 500, 2, "战地医院累计恢复队友#点生命。"),
        new("airTime", 160, 1, "大家合计有#秒没踩地面。"),
        new("controlled", 15, 2, "被迫位移或受控#次，方向键集体失业。"),
        new("blade", 45, 2, "天空飞过#道剑气。"),
        new("slaps", 20, 2, "两边合计回球#次，裁判表示很忙。"),
        new("wrong", 12, 1, "全场合计答错#次，建议集体补课。"),
        new("carnivalKills", 30, 2, "光是狂欢就产生#次击杀。"),
        new("carnivalDeaths", 36, 2, "狂欢期间大家回出生点报到#次。")
    ];

    internal static readonly Cue[] Common =
    [
        new("kills", 10, 3, "本轮独揽#杀。"),
        new("assists", 5, 2, "送出#次有效助攻。"),
        new("streak", 6, 3, "一条命连拿#杀。"),
        new("airKills", 3, 2, "连续向地面发货，空中拿下#杀。"),
        new("headshots", 6, 3, "单轮拿到#次爆头击杀。"),
        new("knife", 4, 3, "带刀上岗，一刀一个共#人。"),
        new("nonGun", 5, 2, "没靠枪械也拿下#杀。"),
        new("shots", 240, 1, "为弹药厂贡献了#发销量。"),
        new("controlled", 6, 1, "被控制或推拉#次。"),
        new("throws", 12, 1, "一轮投了#件道具，背包是个谜。"),
        new("suicides", 3, 1, "和自己交手了#次。"),
        new("clutch", 3, 4, "独自拿下1对#的残局。"),
        new("net", 12, 3, "单人贡献#点净积分。"),
        new("carnivalKills", 10, 2, "狂欢阶段就拿了#杀。"),
        new("carnivalDeaths", 8, 1, "在狂欢阶段试用了#次复活服务。")
    ];

    private static double Value(ChaosLine player, string key) => key switch
    {
        "kills" => player.Kills, "deaths" => player.Deaths, "damage" => player.Damage,
        "assists" => player.Assists, "net" => player.Net, "carnivalKills" => player.CarnivalKills,
        _ => player[key]
    };

    private static Moment? Render(Cue cue, string section, string actor, string name, double value)
    {
        if (value < cue.At) return null;
        return new(section + "." + cue.Stat, actor, name + cue.Copy.Replace("#", value.ToString("0.#")),
            cue.Priority, Rank: value / cue.At, Carnival: cue.Stat.StartsWith("carnival", StringComparison.Ordinal));
    }

    public static IEnumerable<Moment> Build(ChaosEvidence round, int winner)
    {
        var players = round.Players.Values.ToArray();
        foreach (var cue in Totals)
            if (Render(cue, "total", "", "", players.Sum(p => Value(p, cue.Stat))) is { } stat) yield return stat;
        foreach (var p in players)
        {
            foreach (var cue in Games[round.Game - 1])
                if (Render(cue, $"F{round.Game:00}", p.Id, p.Name, Value(p, cue.Stat)) is { } game) yield return game;
            foreach (var cue in Common)
                if (Render(cue, "common", p.Id, p.Name, Value(p, cue.Stat)) is { } line) yield return line;
            foreach (var target in players)
            {
                if (p == target) continue;
                foreach (var moment in Pair(p, target, winner)) yield return moment;
            }
        }
    }

    // Sixteen rivalries and four teammate interactions, all scoped to the current round.
    private static IEnumerable<Moment> Pair(ChaosLine p, ChaosLine q, int winner)
    {
        Moment PairLine(string key, string text, double rank, int priority = 2) =>
            new("pair." + key, p.Id, text, priority, Rank: rank);
        string a = p.Name, b = q.Name;
        if (p.Team == q.Team)
        {
            int healed = p.Healed.GetValueOrDefault(q.Id);
            if (healed >= 180) yield return PairLine("medic", $"{a}给{b}回了{healed}点血，病历已装订。", healed / 180d);
            if (p.Kills >= 4 && q.Assists >= 3)
                yield return PairLine("duo", $"{a}拿了{p.Kills}杀，同队的{b}送出{q.Assists}次助攻。", p.Kills + q.Assists);
            if (p["plant"] > 0 && q["clutch"] >= 2 && winner == p.Team)
                yield return PairLine("handoff", $"{a}负责安包，{b}负责赢下残局。", q["clutch"], 3);
            if (p["quizFirst"] >= 2 && q["wrong"] >= 3)
                yield return PairLine("class", $"同一间教室，{a}抢到{p["quizFirst"]}次第一，{b}答错{q["wrong"]}次。", p["quizFirst"]);
            yield break;
        }

        int kills = p.Victims.GetValueOrDefault(q.Id);
        int returns = q.Victims.GetValueOrDefault(p.Id);
        if (kills == 0) yield break;
        if (kills >= 3) yield return PairLine("repeat", $"{a}本回合已经送走{b}共{kills}次，熟客免排队。", kills / 3d);
        if (kills >= 3 && returns == 0) yield return PairLine("debt", $"{a}对{b}打出了{kills}比0的个人小比分。", kills / 3d);
        if (kills >= 2 && returns >= 2 && string.CompareOrdinal(p.Id, q.Id) < 0)
            yield return PairLine("rivals", $"{a}与{b}互相送走了{kills + returns}次，直接约下一场吧。", kills + returns);
        if (kills >= 3 && kills == returns && string.CompareOrdinal(p.Id, q.Id) < 0)
            yield return PairLine("even", $"{a}与{b}各取{kills}杀，两清。", kills, 3);
        if (kills >= 2 && kills == p.Kills) yield return PairLine("fan", $"{a}的{kills}次击杀名单上只有{b}。", kills);
        if (kills >= 2 && kills == q.Deaths) yield return PairLine("shadow", $"{b}每次倒下都能看到{a}的名字。", kills);
        if (kills >= 2 && winner == q.Team && returns == 0)
            yield return PairLine("team", $"{a}两次以上击败{b}，回合却归了{b}那边。", kills);
        if (q["streak"] >= 5 && q.Deaths == 1) yield return PairLine("nemesis", $"{b}一条命拿了{q["streak"]}杀，唯一的死因是{a}。", q["streak"], 3);
        if (q.Kills >= 4 && p.Kills == 1) yield return PairLine("pick", $"{a}只拿一杀，挑的正是拿下{q.Kills}杀的{b}。", q.Kills / 4d);
        if (p["knife"] >= 2 && p["knife"] == p.Kills && kills >= 2)
            yield return PairLine("duel", $"{b}接连{kills}次倒在{a}的刀下。", kills);
        if (p["headshots"] >= 3 && p["headshots"] == p.Kills && kills >= 2)
            yield return PairLine("head", $"{a}本回合全是爆头，其中{kills}个来自{b}。", kills, 3);
        if (p["firstKill"] is > 0 and <= 4 && p.Kills == 1)
            yield return PairLine("early", $"{a}开打{p["firstKill"]:0.0}秒就击败了{b}，然后收工。", 4 / p["firstKill"]);
        if (kills >= 2 && p.Net <= 0 && q.Net >= 3)
            yield return PairLine("objective", $"{a}赢了{kills}次交手，{b}却净得{q.Net}分。", q.Net);
        if (p["defuse"] > 0 && q["plant"] > 0)
            yield return PairLine("override", $"{a}解决了安包的{b}，还亲手拆掉了炸弹。", 1);
        if (p["clutch"] >= 2 && winner == p.Team && q["headshots"] >= 2)
            yield return PairLine("finish", $"{b}连拿爆头，回合却被{a}用1对{p["clutch"]}翻走了。", p["clutch"], 3);
        if (p["airKills"] == p.Kills && kills >= 2)
            yield return PairLine("airs", $"{a}在空中击败{b}共{kills}次。", kills);
    }
}
