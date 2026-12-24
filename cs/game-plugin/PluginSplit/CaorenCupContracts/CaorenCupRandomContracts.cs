using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;

namespace CaorenCup.Contracts;

public static class RandomBuffCategories
{
    public const string Ranged = "远攻";
    public const string Melee = "近战";
    public const string Defense = "防御";
    public const string Mobility = "机动";
    public const string Resource = "资源";
    public const string Magic = "魔法";
    public const string Control = "控场";

    public static IReadOnlyList<string> All { get; } = Array.AsReadOnly(
        new[] { Ranged, Melee, Defense, Mobility, Resource, Magic, Control });
}

public enum RandomDescriptionMode { Detailed, Simple, Complete }

public sealed record RandomBuffView(string Key, string DisplayId, string Name, string Quality,
    string Category, string SimpleDescription, string DetailedDescription, int Level, int MaxLevel, int Cost)
{
    public string? SecondaryCategory { get; init; }
    public string CategoryLabel => SecondaryCategory is null ? Category : $"{Category}/{SecondaryCategory}";
    public string Scope { get; init; } = "个人";
    public bool Active { get; init; }
    public long? SaleCouponDelta { get; init; }
    public string NumericDescription { get; init; } = "";

    public string Description(RandomDescriptionMode mode) => mode switch
    {
        RandomDescriptionMode.Simple => SimpleDescription,
        RandomDescriptionMode.Complete => DetailedDescription,
        _ => NumericDescription.Length > 0 ? NumericDescription : DetailedDescription
    };
}
public enum RandomBaseStat { Speed, Health, Damage }
public readonly record struct RandomBaseLevels(int Speed, int Health, int Damage)
{
    public int Level(RandomBaseStat stat) => stat switch
    {
        RandomBaseStat.Speed => Speed,
        RandomBaseStat.Health => Health,
        RandomBaseStat.Damage => Damage,
        _ => throw new ArgumentOutOfRangeException(nameof(stat))
    };
}

// Extra data for the open shop only. Combat HUD polling does not project the next level of every card.
public sealed record RandomBaseChange(RandomBaseStat Stat, int Level, int Cost, float Before, float After);
public sealed record RandomShopInfo(int PurchaseLimit, int DirectedInterval,
    IReadOnlyList<RandomBaseChange> Upgrades, long? Invested, RandomBuffView? NextLevel);

public sealed record RandomPlayerView(long Revision, int Round, int Coupons, bool CanPurchase,
    bool CanReroll, bool CanExchange, string Status, IReadOnlyList<RandomBuffView> Offers,
    IReadOnlyList<RandomBuffView> Owned)
{
    public int ExchangesUsed { get; init; }
    public int ExchangeLimit { get; init; }
    public bool CanReorder { get; init; }
    public bool DirectedRound { get; init; }
    public bool DirectedUsed { get; init; }
    public IReadOnlyList<RandomBuffView> DirectedOffers { get; init; } = [];
    public IReadOnlyList<string> Undoable { get; init; } = [];
    public string LockedKey { get; init; } = "";
    public int PerformanceCoupons { get; init; }
    public bool CanLock { get; init; }
    public bool CanSkip { get; init; }
    public bool CanSellBuffs { get; init; }
    public int PurchasesRemaining { get; init; }
    public int RerollCost { get; init; }
    public int ExchangeCost { get; init; } = 500;
    public bool CanUpgradeBase { get; init; }
    public RandomBaseLevels BaseLevels { get; init; }
    public RandomBuffView? PendingActiveCard { get; init; }
    public IReadOnlyList<RandomActiveBinding> ActiveBindings { get; init; } = [];
    public RandomSkillKeys SkillKeys { get; init; }
    public IReadOnlyList<RandomSkillView> Skills { get; init; } = [];
}
public sealed record RandomActiveBinding(int Slot, RandomBuffView Card)
{
    public static string InputLabel(int slot) => default(RandomSkillKeys).Label(slot);
}
public sealed record RandomSkillView(string Key, string Name, bool Available, string Status);
public sealed record RandomBlindView(uint CoveredTiles, string Distances);
public sealed record RandomGrenadeOverview(int Total, int Smoke, int Fire, int HighExplosive, int Flash, int Decoy);
public sealed record RandomOverviewStats(int MaxHealth, float KnifeSpeed, float DamageMultiplier, float BodyScale,
    RandomGrenadeOverview Grenades, float DamageReduction);
public sealed record RandomAdminPlayerView(string SteamId, string Name, int Team, bool Connected,
    bool Participating, int Coupons, bool PurchasedThisRound, bool RerolledThisRound,
    bool ExchangedThisRound, IReadOnlyList<RandomBuffView> Owned)
{
    public bool IsBot { get; init; }
    public long Revision { get; init; }
    public int PerformanceCoupons { get; init; }
    public int PurchasesThisRound { get; init; } = PurchasedThisRound ? 1 : 0;
    public int RerollsThisRound { get; init; } = RerolledThisRound ? 1 : 0;
    public int ExchangesThisRound { get; init; } = ExchangedThisRound ? 1 : 0;
}
public sealed record RandomAdminView(int Round, bool Running, IReadOnlyList<RandomAdminPlayerView> Players)
{
    public IReadOnlyList<RandomBuffView> Catalog { get; init; } = [];
}
public sealed record RandomDebugRequest(string Operation, string TargetKey, string BuffKey = "", int Level = 1,
    long ExpectedRevision = 0, bool TeamScope = false);

/// <summary>菜单只接收快照。全部交易由Random供应者重新验证身份、阶段与版本。</summary>
public interface ICaorenCupRandomApi
{
    bool IsRunning { get; }
    // Optional managed-only preview. Safe off the game thread; does not use a live player or match.
    RandomPlayerView? CreateWarmupPreview() => null;
    RandomPlayerView? GetView(CCSPlayerController player);
    RandomShopInfo? GetShopInfo(CCSPlayerController player, string selectedKey, long revision) => null;
    RandomOverviewStats? GetOverviewStats(CCSPlayerController player);
    RandomBlindView? GetBlindView(CCSPlayerController player) => null;
    bool IsTigaWhite(CCSPlayerController player) => false;
    // Missing/older providers must not turn a private status into a location marker.
    bool AllowsActorCue(CCSPlayerController viewer, CCSPlayerController actor) => false;
    RandomAdminView? GetAdminView(CCSPlayerController administrator);
    GameModeResult Purchase(CCSPlayerController player, string key, long revision);
    GameModeResult UndoPurchase(CCSPlayerController player, string key, long revision) =>
        GameModeResult.Fail("当前模式版本不支持撤销。");
    GameModeResult DirectedUpgrade(CCSPlayerController player, string key, long revision) =>
        GameModeResult.Fail("当前模式版本不支持定向升级。");
    GameModeResult SwapSlots(CCSPlayerController player, int first, int second, long revision) =>
        GameModeResult.Fail("当前模式版本不支持换位。");
    GameModeResult Sell(CCSPlayerController player, string key, long revision);
    GameModeResult ResolveActiveChoice(CCSPlayerController player, string discardKey, long revision);
    GameModeResult SkipDraft(CCSPlayerController player, long revision);
    GameModeResult Reroll(CCSPlayerController player, long revision);
    GameModeResult Exchange(CCSPlayerController player, long revision);
    GameModeResult UpgradeBase(CCSPlayerController player, RandomBaseStat stat, long revision);
    GameModeResult SetLock(CCSPlayerController player, string key, long revision);
    GameModeResult Activate(CCSPlayerController player, string key, long revision);
    GameModeResult Debug(CCSPlayerController administrator, RandomDebugRequest request);
}

public static class CaorenCupRandomAccess
{
    private static readonly PluginCapability<ICaorenCupRandomApi?> Capability = new("caorencup:random:v1");
    private static ICaorenCupRandomApi? _current;
    private static bool _registered;
    public static void Publish(ICaorenCupRandomApi api)
    {
        if (_current is not null && !ReferenceEquals(_current, api))
            throw new InvalidOperationException("Random provider already registered.");
        if (!_registered) { Capabilities.RegisterPluginCapability(Capability, () => _current); _registered = true; }
        _current = api;
    }
    public static void Withdraw(ICaorenCupRandomApi api) { if (ReferenceEquals(_current, api)) _current = null; }
    public static ICaorenCupRandomApi? TryGet() => _registered ? Capability.Get() : null;
}
