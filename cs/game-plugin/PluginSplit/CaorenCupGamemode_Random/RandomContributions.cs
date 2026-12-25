namespace CaorenCup.Gamemodes.Random;

internal sealed class CardEvidence
{
    // Different dimensions stay separate; a related kill is not direct damage.
    private readonly Dictionary<string, long> values = new(StringComparer.Ordinal);
    public void Add(string metric, int value, bool peak)
    {
        if (value <= 0) return;
        long old = values.GetValueOrDefault(metric);
        values[metric] = peak ? Math.Max(old, value) : old + value;
    }

    public IReadOnlyDictionary<string, long> Snapshot() => new Dictionary<string,long>(values);
    public long Total(string key) => values.GetValueOrDefault(key);

    public (string Text, double Weight) Summary()
    {
        var parts = new List<string>(5);
        void Show(string key, string caption, string suffix = "", double divisor = 1)
        {
            if (parts.Count < 5 && Total(key) > 0)
                parts.Add($"{caption}{Total(key) / divisor:0.##}{suffix}");
        }
        Show("cardDamage", "直接伤害 ");
        Show("bonusDamage", "额外伤害 ");
        Show("cardKills", "击杀 ");
        Show("assistedKills", "关联击杀 ");
        Show("blocked", "吸收 ");
        Show("resisted", "减免 ");
        Show("healing", "有效治疗 ");
        Show("teammateHeal", "队友治疗 ");
        Show("saves", "免死 ", " 次");
        Show("survived", "触发后存活 ", " 轮");
        Show("won", "触发后获胜 ", " 轮");
        Show("controls", "控制 ", " 次");
        Show("scans", "发现 ", " 人次");
        Show("supplied", "补给 ", " 颗");
        Show("bullets", "补弹 ", " 发");
        Show("returns", "返还 ", " 发");
        Show("shots", "射击 ", " 发");
        Show("lost", "溢出 ", " 颗");
        Show("summons", "召唤 ", " 只");
        Show("blasts", "引爆 ", " 次");
        Show("destroyed", "被摧毁 ", " 次");
        Show("hits", "命中 ", " 次");
        Show("healedShield", "回盾 ");
        Show("broken", "破盾 ", " 次");
        Show("layer", "最高 ", " 层");
        Show("height", "最高上升 ", " 单位");
        Show("travel", "位移 ", " 单位");
        Show("peakSpeed", "最高移速 ");
        Show("duration", "生效 ", " 秒", 1000);
        Show("relatedShots", "关联射击 ", " 发");
        Show("relatedHits", "关联命中 ", " 次");
        Show("standing", "存活 ", " 秒", 1000);
        Show("topDamage", "单次伤害峰值 ");
        Show("casts", "发动 ", " 次");
        Show("triggers", "触发 ", " 次");
        // Observed effects belong only in history; none enter the core-card ranking below.
        Show("redirects", "反弹改向 ", " 次");
        Show("expandedOpenings", "开战已下发扩容 ", " 轮");
        Show("hasteEntries", "持牌进烟 ", " 次");
        Show("smallOpenings", "缩身开战 ", " 轮");
        Show("healthHalvings", "生命上限减半 ", " 次");
        Show("refillBullets", "空匣补弹 ", " 发");
        Show("soundEchoes", "生成声音残影 ", " 次");
        Show("duelRestored", "对决实际回血 ", " 点");
        Show("returnFlashes", "生成返闪 ", " 颗");
        Show("knifeBoosts", "空挥加速生效 ", " 次");
        Show("rounds", "持有 ", " 轮");
        // This is only a selection weight for the build's highlighted card, never a damage total.
        double weight = Total("casts") + Total("triggers") +
            Total("cardKills") * 8 + Total("assistedKills") * 2 + Total("saves") * 5 +
            (Total("cardDamage") + Total("bonusDamage") + Total("healing") + Total("teammateHeal") +
             Total("blocked") + Total("resisted")) / 100d + Total("controls") + Total("scans") * .5 +
            Total("supplied") * .5 + Total("duration") / 10000d + Total("layer") +
            Total("hits") * .25 + Total("returns") * .1;
        return (string.Join(" · ", parts), weight);
    }
}

public sealed partial class RandomMatch
{
    private readonly Dictionary<(string Player, string Card), CardEvidence> _cardProof = [];

    internal void RecordObservedFact(string id, string card, string metric, int amount)
    {
        if (amount <= 0 || Level(id, card) == 0) return;
        AddEvidence(id, metric, amount, card, false);
    }

    internal void Combat(string id, string key, int value = 1, string card = "") =>
        AddEvidence(id, key, value, card, false);

    internal void MaxCombat(string id, string key, int value = 1, string card = "") =>
        AddEvidence(id, key, value, card, true);

    private void AddEvidence(string id, string metric, int value, string card, bool peak)
    {
        if (value <= 0 || !Running || !RoundOpen || Trading || id.StartsWith("bot:", StringComparison.Ordinal)) return;
        if (card.Length == 0)
        {
            Tally(id, metric, value, peak);
            return;
        }
        var pair = (id, card);
        if (!_cardProof.TryGetValue(pair, out var proof)) _cardProof[pair] = proof = new();
        proof.Add(metric, value, peak);
    }

    internal (string Text, double Weight) Contribution(string id, string key) =>
        _cardProof.TryGetValue((id, key), out var proof) ? proof.Summary() : ("", 0);

    internal void AdvanceChickenClock(string id, float elapsed)
    {
        lock (_gate)
        {
            if (!RoundOpen || Trading || elapsed <= 0 || !float.IsFinite(elapsed) ||
                !_players.TryGetValue(id, out var player) || player.Round != Round ||
                player.ChickenClockFinished || !player.Levels.ContainsKey(ReferenceBuffs.ChickenGrowth)) return;
            player.ChickenSeconds += elapsed;
        }
    }

    internal void RecordChickenLayer(string id)
    {
        lock (_gate)
        {
            if (!RoundOpen || Trading || !_players.TryGetValue(id, out var player) || player.Round != Round) return;
            int count = player.Growth.GetValueOrDefault(ReferenceBuffs.ChickenGrowth);
            MaxCombat(id, "layer", count, ReferenceBuffs.ChickenGrowth);
            if (count != 8 || player.ChickenClockFinished) return;
            player.ChickenClockFinished = true;
            MaxCombat(id, "chickenFullMs", Math.Max(1, (int)Math.Round(player.ChickenSeconds * 1000)));
        }
    }

    internal void ResetCombatBook() => _cardProof.Clear();
}

internal static class BattleRules
{
    public static int Credited(int actual, int credited, bool special) =>
        Math.Min(Math.Max(0, actual), special ? Math.Max(0, 500 - credited) : int.MaxValue);

    public static (int Direct, int Extra) Split(int actual, float baseline, float bonus, float submitted)
    {
        if (actual <= 0 || baseline <= 0 || bonus <= 0 || submitted <= 0) return (Math.Max(actual, 0), 0);
        int extra = (int)Math.Round(actual * Math.Clamp((double)baseline * bonus / submitted, 0, 1));
        return (actual - extra, extra);
    }

    public static bool Critical(int hp, int max, int shield, bool immune) =>
        hp is > 0 and <= 10 && hp * 10 <= max && shield == 0 && !immune;

    public static bool FourDistinct(HashSet<string>[] victims)
    {
        var chosen = new HashSet<string>(StringComparer.Ordinal);
        bool Pick(int source)
        {
            if (source == 4) return true;
            foreach (var victim in victims[source])
            {
                if (!chosen.Add(victim)) continue;
                if (Pick(source + 1)) return true;
                chosen.Remove(victim);
            }
            return false;
        }
        return victims.Length == 4 && victims.All(v => v.Count > 0) && Pick(0);
    }
}
