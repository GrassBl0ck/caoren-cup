using CaorenCup.Contracts;

namespace CaorenCup.Gamemodes.Random;

// Permanent identifiers from the review, not array positions. Retired numbers
// (22, 30–32, 53 and 58) must not be reused by later balance changes.
internal sealed class RandomHonorLedger
{
    internal enum Measure { Total, Highest, Fastest, Final, Hidden }
    internal sealed record Rule(int Number, string Title, string Key, string Caption,
        int Minimum = 1, Measure Kind = Measure.Total)
    {
        public int Category => Number switch
        {
            <= 10 => 1, <= 20 => 2, <= 32 => 3, <= 48 => 4,
            61 or >= 63 => 6, _ => 5
        };
    }

    internal static readonly IReadOnlyList<Rule> Catalog = new Rule[]
    {
        new(1, "战争机器", "honorDamage", "荣誉伤害", 3000),
        new(2, "杀人如麻", "kill", "敌方击杀", 15),
        new(3, "枪枪到头", "headKills", "枪械爆头率"),
        new(4, "一枪入魂", "shotPeak", "致命一枪理论伤害", 300, Measure.Highest),
        new(5, "孤胆英雄", "clutchWin", "独自赢下残局", 2),
        new(6, "以一敌百", "clutchSize", "最大残局", 3, Measure.Highest),
        new(7, "极限反杀", "lowKills", "极限残血击杀", 2),
        new(8, "大杀特杀", "spree", "单命连杀", 5, Measure.Highest),
        new(9, "冷兵器时代", "knifeKills", "直接刀杀", 3),
        new(10, "爆破专家", "bombPoints", "爆破积分", 5),
        new(11, "战地神医", "healTeam", "有效治疗队友"),
        new(12, "医学奇迹", "healSelf", "实际自疗"),
        new(13, "铜墙铁壁", "mitigated", "减免伤害"),
        new(14, "不死之身", "tankLife", "单命承伤并存活", 500, Measure.Highest),
        new(15, "阎王克星", "saved", "免死次数"),
        new(16, "死而复生", "revives", "成功复活"),
        new(17, "后勤部长", "supplyTeam", "为队友补给投掷物"),
        new(18, "情报头子", "scanned", "扫描发现敌人人次"),
        new(19, "最佳绿叶", "assist", "助攻"),
        new(20, "命悬一线", "lowSurvive", "残血存活回合"),
        new(21, "印钞机", "coupons", "获得强化券（不含返还）"),
        new(23, "头号赌徒", "paidReroll", "付费刷新"),
        new(24, "天选之人", "luck", "自然出金超出预期", 36),
        new(25, "非洲酋长", "luck", "自然出金少于预期", 36),
        new(26, "负重前行", "owned", "最终持有不同强化", 1, Measure.Final),
        new(27, "数值怪物", "baseLevels", "基础强化总等级", 1, Measure.Final),
        new(28, "精益求精", "maxed", "升满的多级强化", 1, Measure.Final),
        new(29, "黄金传说", "gold", "最终持有金卡", 1, Measure.Final),
        new(33, "人体导弹", "landingKills", "高空坠物击杀"),
        new(34, "禽类统帅", "chickenKills", "鸡群击杀"),
        new(35, "肯德基供应商", "chickenFullMs", "散养加餐满层用时", 1, Measure.Fastest),
        new(36, "合法飞行", "flightMs", "有效飞行", 30000),
        new(37, "泥头车", "ramKills", "冲撞击杀"),
        new(38, "军火批发商", "heThrows", "亲手投出高爆"),
        new(39, "纵火犯", "fireDamage", "燃烧伤害"),
        new(40, "生化武器", "smokeDamage", "毒烟伤害"),
        new(41, "吸血鬼", "drain", "嗜血时刻实际吸血"),
        new(42, "放血疗法", "bleedDamage", "流血伤害"),
        new(43, "空中狙神", "airSniper", "空中狙击击杀"),
        new(44, "膝盖终结者", "legKills", "腿脚击杀"),
        new(45, "黑洞领主", "holePeak", "单次黑洞处决敌人", 1, Measure.Highest),
        new(46, "极速传说", "fastKills", "高速枪刀击杀", 3),
        new(47, "忍者", "ninjaKills", "主动破隐偷袭击杀", 3),
        new(48, "生前身后名", "posthumous", "阵亡后击杀"),
        new(49, "人体描边大师", "nearMiss", "连续描边发数", 15, Measure.Highest),
        new(50, "白忙活了", "emptyDamage", "落败且零击杀的单轮有效伤害", 400, Measure.Highest),
        new(51, "刮痧宗师", "scratch", "击杀同一敌人用枪命中", 15, Measure.Highest),
        new(52, "闪光弹代言人", "blindMs", "累计致盲"),
        new(54, "身不由己", "forced", "遭敌方控制", 15),
        new(55, "慈善赌王", "wagerTotal", "有效悬赏", 4),
        new(56, "光速开张", "firstKillMs", "开战至首杀", 1, Measure.Fastest),
        new(57, "第二人生", "reviveKills", "复活后击杀", 5),
        new(59, "鸡都不如", "chickenMargin", "鸡群比本人直接击杀多"),
        new(60, "光明使者", "flashAssists", "有效闪光助攻", 5),
        new(61, "冤冤相报", "revengeLoop", "同一回合互相复活复仇", 1, Measure.Hidden),
        new(62, "光速下班", "overdriveDeathMs", "发动超载后阵亡用时", 1, Measure.Fastest),
        new(63, "我即是天灾", "landingPeak", "一次高空坠物击杀至少四人", 4, Measure.Hidden),
        new(64, "鸡飞狗跳", "chickenPeak", "一群鸡击杀至少四人", 4, Measure.Hidden),
        new(65, "赌神", "tripleGold", "一次手动刷新同时抽出三张新金卡", 1, Measure.Hidden),
        new(66, "阎王今天不上班", "savedRevivedAlive", "同一回合免死、复活并存活", 1, Measure.Hidden),
        new(67, "一滴也够", "oneHpSpree", "保持一滴血连杀三人", 3, Measure.Hidden),
        new(68, "人在做，鸡在看", "chickenClutch", "阵亡后鸡群完成绝杀并获胜", 1, Measure.Hidden),
        new(69, "时间管理大师", "halfAliveWin", "生命上限折半至一仍存活获胜", 1, Measure.Hidden),
        new(70, "黑洞快递", "holeDelivery", "强移敌方黑洞使其处决队友", 1, Measure.Hidden),
        new(71, "地狱归来", "reviveClutch", "复活后独自赢下至少一打三", 1, Measure.Hidden),
        new(72, "我不需要枪", "noGunWin", "一轮无枪伤击杀三名不同敌人并获胜", 3, Measure.Hidden),
        new(73, "来自未来的快递", "ghostRevenge", "死亡遗产击杀了自己的击杀者", 1, Measure.Hidden),
        new(74, "草台杯之神", "allRounder", "枪、刀、手投和强化各杀不同敌人并获胜", 1, Measure.Hidden)
    };

    private readonly Dictionary<string, long> _values = new(StringComparer.Ordinal);
    private int _draws, _golds;
    private double _expected, _variance;
    internal int Rounds { get; private set; }
    private long Value(string key) => _values.GetValueOrDefault(key);

    internal void Draw(double chance, bool gold)
    {
        if (chance is <= 0 or >= 1 || !double.IsFinite(chance)) return;
        _draws++;
        if (gold) _golds++;
        _expected += chance;
        _variance += chance * (1 - chance);
    }

    internal void Finish(IReadOnlyDictionary<string, long> round, bool lost)
    {
        Rounds++;
        // These values must come from the same clutch. Two maxima in different
        // rounds would give a player a feat they never performed.
        long size = round.GetValueOrDefault("clutchSize"), kills = round.GetValueOrDefault("clutchKills");
        if (kills >= 3 && (size > Value("clutchSize") || size == Value("clutchSize") && kills > Value("clutchKills")))
        {
            _values["clutchSize"] = size;
            _values["clutchKills"] = kills;
        }
        foreach (var (key, amount) in round)
        {
            if (key is "clutchSize" or "clutchKills") continue;
            if (key == "emptyDamage" && (!lost || round.GetValueOrDefault("kill") != 0)) continue;
            long previous = Value(key);
            _values[key] = key switch
            {
                "shotPeak" or "spree" or "tankLife" or "holePeak" or "nearMiss" or "emptyDamage" or
                "scratch" or "landingPeak" or "chickenPeak" or "oneHpSpree" or "noGunWin" => Math.Max(previous, amount),
                "firstKillMs" or "chickenFullMs" or "overdriveDeathMs" =>
                    amount <= 0 ? previous : previous == 0 ? amount : Math.Min(previous, amount),
                "owned" or "gold" or "baseLevels" or "maxed" => amount,
                _ => previous + amount
            };
        }
        _values["chickenMargin"] = Value("chickenKills") - Value("directKills");
    }

    internal string Economy(int balance, RandomBaseLevels levels) =>
        $"收入 {Value("coupons")} · 返还 {Value("refund")} · 支出 {Value("spent")}" +
        (Value("adminCoupons") != 0 ? $" · 管理调整 {Value("adminCoupons"):+0;-0}" : "") + $" · 结余 {balance} 券\n" +
        $"基础强化　生命 {levels.Health} 级 · 移速 {levels.Speed} 级 · 伤害 {levels.Damage} 级";

    internal IEnumerable<HonorOffer> Candidates(string id)
    {
        foreach (var rule in Catalog)
        {
            if ((rule.Kind is Measure.Total or Measure.Final) && Rounds < 12) continue;
            long amount = Value(rule.Key);
            double rank = amount, tie = 0;
            string title = rule.Title;
            bool hidden = rule.Kind == Measure.Hidden;
            string reason = hidden ? rule.Caption : $"{rule.Caption} {amount}";
            if (rule.Number is 24 or 25)
            {
                if (_draws < rule.Minimum || _variance <= 0) continue;
                // Standardized deviation across non-identical per-slot probabilities.
                rank = (_golds - _expected) / Math.Sqrt(_variance) * (rule.Number == 24 ? 1 : -1);
                if (rank < 1) continue;
                reason = $"随机卡位 {_draws}，预计出金 {_expected:0.#} 张，实际 {_golds} 张";
            }
            else if (amount < rule.Minimum) continue;
            else if (rule.Number == 3)
            {
                long gun = Value("gunKills");
                if (gun < 10 || amount * 5 < gun * 2) continue;
                rank = (double)amount / gun;
                reason = $"枪械击杀 {gun}，其中爆头 {amount}（{rank:P0}）";
            }
            else if (rule.Number == 6)
            {
                tie = Value("clutchKills");
                reason = $"独自面对 {amount} 人，亲手击杀 {tie} 名不同敌人并翻盘";
            }
            else if (rule.Number == 55)
            {
                long won = Value("wagerWon");
                if (won > amount - won) title = "赏金猎人";
                reason = $"有效悬赏 {amount} 次，自己领取 {won} 次，对手领取 {amount - won} 次";
            }
            else if (rule.Key.EndsWith("Ms", StringComparison.Ordinal))
            {
                if (rule.Number == 56 && amount > 10000) continue;
                if (rule.Kind == Measure.Fastest) rank = 1d / amount;
                reason = $"{rule.Caption} {amount / 1000d:0.###} 秒";
            }
            yield return new(rule.Number, title, rule.Category, id, rank, tie, reason, hidden);
        }
    }
}
