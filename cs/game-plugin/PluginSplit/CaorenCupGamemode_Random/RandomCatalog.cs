using System.Text.Json;
using CaorenCup.Contracts;

namespace CaorenCup.Gamemodes.Random;

internal sealed record RandomEconomySettings(
    int RoundCoupons, int PurchaseLimit, int ExchangeLimit, int ExchangeMoneyStep, int FreeRerolls,
    int PerformanceCap, int KillCoupons, int OtherPerformanceCoupons, int GoldAfterMisses, bool FirstRoundBlue,
    int DirectedInterval, int FreezeSeconds, int DirectedExtraSeconds,
    Dictionary<string, int> NaturalUpgrade, Dictionary<string, int> DirectedUpgrade, TierWeights[] Weights)
{
    internal int FreezeDuration(int round) => FreezeSeconds + (IsDirected(round) ? DirectedExtraSeconds : 0);
    internal bool IsDirected(int round) => DirectedInterval > 0 && round > 0 && round % DirectedInterval == 0;
}

internal sealed record TierWeights(int Through, int B, int A, int S)
{
    public IReadOnlyDictionary<string, int> Rates { get; } = new Dictionary<string, int>
    {
        ["B"] = B, ["A"] = A, ["S"] = S
    }.AsReadOnly();
}

public static class RandomCatalog
{
    public const string Reload = "reload_aftercare";
    public const string Medkit = "pocket_medkit";
    public const string Ghost = "ghost_delivery";
    public const string TeamRescue = "team_rescue";
    public const string Tank = "tank_engine";
    public const string Light = "light_engine";
    public const string GrenadeReserve = "grenade_reserve";
    public const string Nuke = "nuke";
    public const string RootBomb = "root_bomb";
    public const string FirePotion = "fire_potion";
    public const string Hardy = "hardy_frame";
    public const string Wager = "wager";
    public const string FireFeast = "fire_feast";
    public const string Ant = "ant";
    public const string Sniper = "sniper_specialist";
    public const string BloodHe = "blood_he";
    public const string KnifeAccel = "knife_accel";
    public const string QuickScrape = "quick_scrape";
    public const string GlobalInsight = "global_insight";
    public const string BlindMonk = "blind_monk";
    public const string FirstStrike = "first_strike";
    public const string PistolMaster = "pistol_master";
    public const string QuickDash = "quick_dash";
    public const string BlackHole = "black_hole";
    public const string DuelDomain = "duel_domain";
    public const string ArmyTogether = "army_together";
    public const string BestPartners = "best_partners";
    public const string OldEra = "old_era";
    public const string HalfLife = "half_life";
    public const string Tiga = "tiga";
    public const string EnderPearl = "ender_pearl";
    public static string RuleVersion { get; private set; } = "";
    internal static RandomEconomySettings Economy { get; private set; } = null!;
    public static IReadOnlyList<BuffDefinition> Cards { get; } = Load();

    public static BuffDefinition? Find(string input) => Cards.FirstOrDefault(card =>
        string.Equals(card.Key, input, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(card.DisplayId, input, StringComparison.OrdinalIgnoreCase) || card.Name == input);

    private static IReadOnlyList<BuffDefinition> Load()
    {
        using var stream = typeof(RandomCatalog).Assembly.GetManifestResourceStream("CaorenCup.Random.Catalog")
            ?? throw new InvalidOperationException("随机乱斗卡牌目录缺失。");
        var fingerprint = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(stream));
        stream.Position = 0;
        using var document = JsonDocument.Parse(stream);
        RuleVersion = $"{document.RootElement.GetProperty("version").GetString()} / {document.RootElement.GetProperty("masterVersion").GetString()} / {fingerprint}";
        Economy = document.RootElement.GetProperty("economy").Deserialize<RandomEconomySettings>(JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("缺少随机乱斗经济设置。");
        if (Economy.Weights.Length == 0 || Economy.Weights[^1].Through != 24 ||
            Economy.Weights.Any(row => row.Rates.Values.Sum() != 100 || row.Rates.Values.Any(x => x < 0)))
            throw new InvalidDataException("抽取概率无效。");
        var cards = new List<BuffDefinition>();
        foreach (var item in document.RootElement.GetProperty("cards").EnumerateArray())
        {
            var descriptions = item.GetProperty("levels").EnumerateArray().Select(level =>
                new BuffDefinition.Description(level.GetProperty("simple").GetString()!, level.GetProperty("detailed").GetString()!,
                    level.GetProperty("standard").GetString()!)).ToArray();
            var card = new BuffDefinition(item.GetProperty("key").GetString()!, item.GetProperty("displayId").GetString()!,
                item.GetProperty("name").GetString()!, item.GetProperty("category").GetString()!,
                item.GetProperty("simple").GetString()!, item.GetProperty("detailed").GetString()!,
                item.GetProperty("maxLevel").GetInt32(), item.GetProperty("cost").GetInt32())
            {
                SecondaryCategory = item.TryGetProperty("secondaryCategory", out var secondaryCategory)
                    ? secondaryCategory.GetString() : null,
                Quality = item.GetProperty("quality").GetString()!,
                Scope = item.GetProperty("scope").GetString()!,
                Active = item.GetProperty("active").GetBoolean(),
                Repeatable = item.TryGetProperty("repeatable", out var repeatable) && repeatable.GetBoolean(),
                DrawWeight = item.TryGetProperty("drawWeight", out var weight) ? weight.GetDouble() : 1,
                LevelDescriptions = Array.AsReadOnly(descriptions)
            };
            if (card.MaxLevel < 1 || descriptions.Length != card.MaxLevel ||
                descriptions.Any(level => string.IsNullOrWhiteSpace(level.Standard)) ||
                !RandomBuffCategories.All.Contains(card.Category) ||
                (card.SecondaryCategory is { } secondary &&
                    (secondary == card.Category || !RandomBuffCategories.All.Contains(secondary))) ||
                !double.IsFinite(card.DrawWeight) || card.DrawWeight <= 0)
                throw new InvalidOperationException($"卡牌定义无效 {card.Key}");
            cards.Add(card);
        }
        if (cards.Count == 0 || cards.Select(card => card.Key).Distinct(StringComparer.Ordinal).Count() != cards.Count ||
            cards.Select(card => card.DisplayId).Distinct(StringComparer.OrdinalIgnoreCase).Count() != cards.Count)
            throw new InvalidOperationException("随机乱斗卡池不得为空，且卡牌键与展示编号必须唯一。");
        return cards.AsReadOnly();
    }
}
