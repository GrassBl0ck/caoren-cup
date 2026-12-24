using System.Globalization;
using CaorenCup.Contracts;

namespace CaorenCup.Gamemodes.Random;

// A mode preset is a set of values, not a second source of economy rules.
internal sealed record RandomCustomRules(RandomEconomySettings Economy, IReadOnlyList<string> Disabled)
{
    internal static readonly RandomCustomRules Standard = new(RandomCatalog.Economy, []);
    internal bool Custom => Disabled.Count > 0 || Economy != RandomCatalog.Economy;

    internal static readonly GameModeCvarDefinition[] Options =
    [
        new("css_random_income", GameModeCvarType.Integer, "4", "1", "20"),
        new("css_random_cap", GameModeCvarType.Integer, "4", "0", "10"),
        new("css_random_buys", GameModeCvarType.Integer, "2", "1", "5"),
        new("css_random_free", GameModeCvarType.Integer, "1", "0", "5"),
        new("css_random_exchanges", GameModeCvarType.Integer, "3", "0", "10"),
        new("css_random_upgrade", GameModeCvarType.Integer, "4", "0", "12"),
        new("css_random_freeze", GameModeCvarType.Integer, "25", "15", "60"),
        new("css_random_extra", GameModeCvarType.Integer, "10", "0", "30"),
        new("css_random_cards", GameModeCvarType.Text, "all")
    ];

    internal static GameModeResult Parse(IReadOnlyDictionary<string, string> overrides, out RandomCustomRules rules)
    {
        rules = Standard;
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in overrides)
        {
            if (!key.StartsWith("css_random_", StringComparison.OrdinalIgnoreCase)) continue;
            var option = Options.FirstOrDefault(item => item.Name.Equals(key, StringComparison.OrdinalIgnoreCase));
            if (option is null || !values.TryAdd(key, value))
                return GameModeResult.Fail("存在未知或重复的随机乱斗参数。");
            if (string.IsNullOrEmpty(value) || value.Length > 2048 ||
                (option.Type == GameModeCvarType.Integer && !value.All(char.IsAsciiDigit)) ||
                !GameModeCvarValidator.TryValidateValue(option, value, out _))
                return GameModeResult.Fail($"随机乱斗参数 {option.Name} 的值无效。");
        }

        var cards = RandomCatalog.Cards;
        var pool = values.GetValueOrDefault("css_random_cards", "all");
        var disabled = Array.Empty<string>();
        if (pool != "all")
        {
            var enabled = new HashSet<string>(StringComparer.Ordinal);
            foreach (var key in pool.Split('.'))
            {
                if (!enabled.Add(key) || !cards.Any(card => card.Key == key))
                    return GameModeResult.Fail("卡池存在空项、重复或未启用的卡牌。");
            }
            if (enabled.Count < 3) return GameModeResult.Fail("初始卡池至少需要 3 张不同的卡牌。");
            disabled = cards.Where(card => !enabled.Contains(card.Key)).Select(card => card.Key).ToArray();
        }

        int Read(string key, int fallback) => values.TryGetValue("css_random_" + key, out var text)
            ? int.Parse(text, CultureInfo.InvariantCulture) : fallback;
        var defaults = RandomCatalog.Economy;
        rules = new(defaults with
        {
            RoundCoupons = Read("income", defaults.RoundCoupons),
            PerformanceCap = Read("cap", defaults.PerformanceCap),
            PurchaseLimit = Read("buys", defaults.PurchaseLimit),
            FreeRerolls = Read("free", defaults.FreeRerolls),
            ExchangeLimit = Read("exchanges", defaults.ExchangeLimit),
            DirectedInterval = Read("upgrade", defaults.DirectedInterval),
            FreezeSeconds = Read("freeze", defaults.FreezeSeconds),
            DirectedExtraSeconds = Read("extra", defaults.DirectedExtraSeconds)
        }, disabled);
        return GameModeResult.Ok(rules.PoolNotice());
    }

    internal string PoolNotice()
    {
        var pool = RandomCatalog.Cards.Where(card => !Disabled.Contains(card.Key)).ToArray();
        var notices = new List<string>();
        if (!pool.Any(card => card.Quality == "B")) notices.Add("无蓝卡，取消首轮保蓝");
        if (!pool.Any(card => card.Quality == "A")) notices.Add("无紫卡");
        if (!pool.Any(card => card.Quality == "S")) notices.Add("无金卡，取消保金");
        if (notices.Count > 0) notices.Add("按剩余品质权重抽取");
        if (pool.Length < 6) notices.Add("新候选不足时无法整页重抽");
        return $"本局卡池 {pool.Length} 张" + (notices.Count == 0 ? "。" : "：" + string.Join("；", notices) + "。");
    }

    internal IEnumerable<string> Announcements()
    {
        var e = Economy;
        var name = (e.RoundCoupons, e.PerformanceCap, e.PurchaseLimit, e.FreeRerolls, e.ExchangeLimit, e.DirectedInterval) switch
        {
            (8, 4, 3, 2, 5, 2) => "富豪乱斗",
            (3, 2, 2, 1, 1, 6) => "穷鬼乱斗",
            _ => "自定义乱斗"
        };
        yield return $"{name}：本局按自定义设置开赛。";
        if (Disabled.Count > 0) yield return PoolNotice();
    }
}
