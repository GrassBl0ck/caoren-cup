using CaorenCup.Contracts;

namespace CaorenCup.Features.InGameMenu;

/// <summary>纯展示逻辑；不在菜单里计算价格、可用性或变更玩家BUFF。</summary>
public static class RandomMenuPresentation
{
    public static readonly string[] QualityCodes = ["D", "C", "B", "A", "S"];
    public static readonly string[] Categories = ["进攻", "防御", "机动", "战术", "补给"];

    public static string OfferDescription(RandomBuffView card, IReadOnlyList<RandomBuffView> owned)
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
        var description = card.SimpleDescription;
        return hint.Length == 0 ? description : $"{description}\n\n搭配提示：{hint.TrimEnd('。')}。";
    }

    public static string CardTitle(RandomBuffView card) => card.Level > 1 ? $"{card.Name}-{card.Level}级" : card.Name;

    public static string CategoryIcon(string category) => category switch
    {
        "进攻" => "attack", "防御" => "defense", "机动" => "mobility", "战术" => "tactics", "补给" => "supply", _ => ""
    };

    /// <summary>成功交易先反馈，再关闭并释放输入；失败只反馈，不改变当前查看状态。</summary>
    public static bool FinishPurchase(GameModeResult result, RandomBuffView awarded, Action<string> notify, Action close)
    {
        if (!result.Success)
        {
            notify(result.Message);
            return false;
        }
        // The offer snapshot describes the awarded level; a successful purchase validated its revision.
        // Pack the details together so every catalog paragraph doesn't take its own chat line.
        var detail = string.Join(" ", awarded.DetailedDescription.Split('\n',
            StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
        notify($"{result.Message}\n{detail}");
        close();
        return true;
    }

    public static string QualityName(string quality) => quality switch
    {
        "D" => "普通", "C" => "精良", "B" => "稀有", "A" => "史诗", "S" => "传说", _ => quality
    };

    public static IReadOnlyDictionary<string, int> CountQualities(IEnumerable<RandomBuffView> owned) =>
        Count(owned, QualityCodes, buff => buff.Quality);

    public static IReadOnlyDictionary<string, int> CountCategories(IEnumerable<RandomBuffView> owned) =>
        Count(owned, Categories, buff => buff.Category);

    private static IReadOnlyDictionary<string, int> Count(IEnumerable<RandomBuffView> owned, string[] keys, Func<RandomBuffView, string> select)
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
        var groups = System.Text.RegularExpressions.Regex.Split(paragraph, @"([0-9]+(?:[.．][0-9]+)?(?:[%％秒次点颗发张米券级])?)");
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
