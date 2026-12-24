using CaorenCup.Contracts;

namespace CaorenCup.Features.InGameMenu;

/// <summary>纯展示逻辑；不在菜单里计算价格、可用性或变更玩家BUFF。</summary>
public static class RandomMenuPresentation
{
    public static int Group(RandomBuffView card) => card.Scope == "团队" ? 3 : card.Active ? 1 : 2;

    public static RandomBuffView[] Collection(RandomPlayerView view, int group)
    {
        return view.Owned.Where(c => group == 0 || Group(c) == group)
            .OrderBy(Group).ThenByDescending(c => view.DirectedOffers.Any(o => o.Key == c.Key)).ToArray();
    }

    public static string BasePreview(RandomBaseChange change)
    {
        string unit = change.Stat == RandomBaseStat.Damage ? "%" : "";
        return $"+{change.Before:0.##}{unit} → +{change.After:0.##}{unit}";
    }

    public static readonly string[] QualityCodes = ["D", "C", "B", "A", "S"];
    public static IReadOnlyList<string> Categories => RandomBuffCategories.All;

    public static string OfferDescription(RandomBuffView card, IReadOnlyList<RandomBuffView> owned,
        RandomDescriptionMode mode = RandomDescriptionMode.Simple)
    {
        bool Has(string key) => owned.Any(buff => buff.Key == key);
        var hint = card.Key switch
        {
            "smoke_haste" when Has("smoke_train") => "烟雾列车铺出的烟，也能让你加速。",
            "smoke_regen" when Has("smoke_train") => "停在烟雾列车铺出的烟里，也能恢复生命。",
            "smoke_train" => string.Join("；", new[]
            {
                Has("smoke_haste") ? "铺出的烟能触发烟中急行" : null,
                Has("smoke_regen") ? "在烟里停留能触发烟中休整" : null
            }.Where(text => text is not null)),
            _ => ""
        };
        if (mode != RandomDescriptionMode.Simple && card.Level > 1 &&
            owned.FirstOrDefault(item => item.Key == card.Key) is { } current &&
            RandomDescriptionRendering.Comparison(current, card) is { Length: > 0 } changes)
            return changes;
        var description = card.Description(mode);
        if (card.Level > 1 && mode != RandomDescriptionMode.Complete) return description;
        return hint.Length == 0 ? description : $"{description}\n\n搭配提示：{hint.TrimEnd('。')}。";
    }

    public static string CardTitle(RandomBuffView card) => card.Level > 1 ? $"{card.Name}-{card.Level}级" : card.Name;

    public static string CategoryIcon(string? category) => category switch
    {
        RandomBuffCategories.Ranged => "rb_category_ranged",
        RandomBuffCategories.Melee => "rb_category_melee",
        RandomBuffCategories.Defense => "rb_category_defense",
        RandomBuffCategories.Mobility => "rb_category_mobility",
        RandomBuffCategories.Resource => "rb_category_resources",
        RandomBuffCategories.Magic => "rb_category_magic",
        RandomBuffCategories.Control => "rb_category_control",
        _ => ""
    };

    public static string ScopeIcon(string scope) => scope == "团队" ? "rb_scope_team" : "rb_scope_personal";

    public static string PriceLabel(int cost) => cost < 0 ? $"+{-(long)cost}" : cost.ToString();

    public static string DescriptionName(RandomDescriptionMode mode) => mode switch
    {
        RandomDescriptionMode.Simple => "简单",
        RandomDescriptionMode.Complete => "完整",
        _ => "详细"
    };

    public static string SaleLabel(long delta, bool available, bool confirming)
    {
        if (!available) return $"余额不足 · 需归还 {-delta} 券";
        var action = confirming ? "确认退牌" : "退牌";
        return delta switch
        {
            > 0 => $"{action} · 返还 {delta} 券",
            < 0 => $"{action} · 归还 {-delta} 券",
            _ => $"{action} · 0 券"
        };
    }

    public static string SelectAction(int cost) => cost switch
    {
        < 0 => $"点击选择 · 返{-(long)cost}券",
        0 => "点击选择 · 免费",
        _ => $"点击选择 · {cost} 券"
    };

    /// <summary>成功交易先反馈；本回合还有购买机会时保留菜单。</summary>
    public static bool FinishPurchase(GameModeResult result, RandomBuffView awarded, Action<string> notify, Action close,
        bool closeAfterPurchase = true, RandomDescriptionMode mode = RandomDescriptionMode.Complete)
    {
        if (!result.Success)
        {
            notify(result.Message);
            return false;
        }
        // The offer snapshot describes the awarded level; a successful purchase validated its revision.
        // Pack the details together so every catalog paragraph doesn't take its own chat line.
        var detail = string.Join(" ", awarded.Description(mode).Split('\n',
            StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        if (mode != RandomDescriptionMode.Simple) detail = RandomDescriptionRendering.ChatText(detail, awarded.Quality);
        notify($"{result.Message}\n{detail}");
        if (closeAfterPurchase) close();
        return closeAfterPurchase;
    }

    public static string QualityName(string quality) => quality switch
    {
        "D" => "普通", "C" => "精良", "B" => "稀有", "A" => "史诗", "S" => "传说", _ => quality
    };

    public static IReadOnlyDictionary<string, int> CountQualities(IEnumerable<RandomBuffView> owned) =>
        Count(owned, QualityCodes, buff => buff.Quality);

    public static IReadOnlyDictionary<string, int> CountCategories(IEnumerable<RandomBuffView> owned) =>
        Count(owned, Categories, buff => buff.Category);

    private static IReadOnlyDictionary<string, int> Count(IEnumerable<RandomBuffView> owned, IReadOnlyList<string> keys, Func<RandomBuffView, string> select)
    {
        var result = keys.ToDictionary(key => key, _ => 0, StringComparer.Ordinal);
        foreach (var buff in owned.DistinctBy(buff => buff.Key))
            if (result.ContainsKey(select(buff))) result[select(buff)]++;
        return result;
    }

    // 保守的行宽与每页行数，完整保留文字；不通过缩小字号容纳详细机制。
    public static IReadOnlyList<string> DescriptionPages(string description) => Paginate(description, 38, 7);

    public static IReadOnlyList<string> OfferDescriptionPages(string description) => Paginate(description, 12, 7);

    private static IEnumerable<string> TextUnits(string paragraph)
    {
        // Keep a number with its decimal part and unit when the short card wraps.
        var groups = System.Text.RegularExpressions.Regex.Split(paragraph, @"([0-9]+(?:[.．][0-9]+)?(?:单位|[%％秒次点颗发张券级])?)");
        for (var i = 0; i < groups.Length; i++)
        {
            if (i % 2 == 1) { yield return groups[i]; continue; }
            var elements = System.Globalization.StringInfo.GetTextElementEnumerator(groups[i]);
            while (elements.MoveNext()) yield return elements.GetTextElement();
        }
    }

    private static IReadOnlyList<string> Paginate(string description, int lineLength, int linesPerPage)
    {
        var lines = new List<string>();
        foreach (var paragraph in description.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            if (paragraph.Length == 0) { lines.Add(""); continue; }
            var line = new System.Text.StringBuilder();
            var count = 0;
            foreach (var unit in TextUnits(paragraph))
            {
                var width = new System.Globalization.StringInfo(unit).LengthInTextElements;
                if (count > 0 && count + width > lineLength)
                {
                    lines.Add(line.ToString());
                    line.Clear();
                    count = 0;
                }
                line.Append(unit);
                count += width;
            }
            if (line.Length > 0) lines.Add(line.ToString());
        }
        return lines.Chunk(linesPerPage).Select(chunk => string.Join("\n", chunk)).DefaultIfEmpty("").ToArray();
    }
}
