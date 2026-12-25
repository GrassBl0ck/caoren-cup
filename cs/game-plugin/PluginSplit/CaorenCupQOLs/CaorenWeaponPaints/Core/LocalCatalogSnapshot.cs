using Newtonsoft.Json.Linq;

namespace CaorenCup.WeaponPaints.Core;

public sealed class LocalCatalogSnapshot
{
    private static readonly IReadOnlyDictionary<CatalogCategory, string> FileNames =
        new Dictionary<CatalogCategory, string>
        {
            [CatalogCategory.Skin] = "skins.json",
            [CatalogCategory.Glove] = "gloves.json",
            [CatalogCategory.Agent] = "agents.json",
            [CatalogCategory.MusicKit] = "music.json",
            [CatalogCategory.Pin] = "collectibles.json",
            [CatalogCategory.Sticker] = "stickers.json",
            [CatalogCategory.Keychain] = "keychains.json"
        };

    private readonly IReadOnlyDictionary<CatalogCategory, IReadOnlyList<CatalogItem>> _items;

    private readonly Dictionary<(int Weapon, int Paint), bool> _legacyModels = new();
    private readonly Dictionary<int, List<int>> _paintsByWeapon = new();

    private LocalCatalogSnapshot(
        IReadOnlyDictionary<CatalogCategory, IReadOnlyList<CatalogItem>> items,
        IReadOnlyList<JObject> legacySkinMetadata)
    {
        _items = items;
        LegacySkinMetadata = legacySkinMetadata;
        foreach (var skin in legacySkinMetadata)
        {
            if (!int.TryParse(skin["weapon_defindex"]?.ToString(), out var weapon)) continue;
            var validPaint = int.TryParse(skin["paint"]?.ToString(), out var paint);
            if (!_paintsByWeapon.TryGetValue(weapon, out var paints))
            {
                paints = [];
                _paintsByWeapon.Add(weapon, paints);
            }
            // Random selection keeps duplicate rows; model lookup uses the first match.
            paints.Add(paint);
            if (validPaint)
                _legacyModels.TryAdd((weapon, paint), skin.Value<bool>("legacy_model"));
        }
    }

    public IReadOnlyList<CatalogItem> this[CatalogCategory category] => _items[category];
    public IEnumerable<CatalogItem> AllItems => _items.Values.SelectMany(items => items);
    public IReadOnlyList<JObject> LegacySkinMetadata { get; }

    public bool IsLegacyModel(int weapon, int paint) =>
        _legacyModels.GetValueOrDefault((weapon, paint), true);

    public int RandomPaint(int weapon) =>
        _paintsByWeapon.TryGetValue(weapon, out var paints) ? paints[Random.Shared.Next(paints.Count)] : 0;

    public static LocalCatalogSnapshot Load(string dataRoot)
    {
        if (string.IsNullOrWhiteSpace(dataRoot))
        {
            throw new ArgumentException("数据目录不能为空。", nameof(dataRoot));
        }

        var englishRoot = Path.Combine(dataRoot, "en");
        var chineseRoot = Path.Combine(dataRoot, "zh-CN");
        var result = new Dictionary<CatalogCategory, IReadOnlyList<CatalogItem>>();
        string? englishSkins = null;

        foreach (var (category, fileName) in FileNames)
        {
            var englishPath = Path.Combine(englishRoot, fileName);
            var chinesePath = Path.Combine(chineseRoot, fileName);
            if (!File.Exists(englishPath) || !File.Exists(chinesePath))
            {
                throw new FileNotFoundException($"缺少物品目录文件：{fileName}");
            }

            var english = File.ReadAllText(englishPath);
            var chinese = File.ReadAllText(chinesePath);
            result[category] = BilingualCatalog.Parse(english, chinese, category);
            if (category == CatalogCategory.Skin)
            {
                englishSkins = english;
            }
        }

        var metadata = JArray.Parse(englishSkins ?? "[]").OfType<JObject>().ToArray();
        return new LocalCatalogSnapshot(result, metadata);
    }
}
