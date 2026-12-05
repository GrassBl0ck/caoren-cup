using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;

namespace CaorenCup.Contracts;

public sealed record RandomBuffView(string Key, string DisplayId, string Name, string Quality,
    string Category, string SimpleDescription, string DetailedDescription, int Level, int MaxLevel, int Cost)
{
    public string Scope { get; init; } = "个人";
    public bool Active { get; init; }
    public bool IsCopy { get; init; }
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

public sealed record RandomPlayerView(long Revision, int Round, int Coupons, bool CanPurchase,
    bool CanReroll, bool CanExchange, string Status, IReadOnlyList<RandomBuffView> Offers,
    IReadOnlyList<RandomBuffView> Owned)
{
    public string LockedKey { get; init; } = "";
    public int PerformanceCoupons { get; init; }
    public bool CanLock { get; init; }
    public bool CanSkip { get; init; }
    public int RerollCost { get; init; } = 1;
    public int ExchangeCost { get; init; } = 500;
    public bool CanUpgradeBase { get; init; }
    public RandomBaseLevels BaseLevels { get; init; }
    public RandomBuffView? PendingActiveCard { get; init; }
    public IReadOnlyList<RandomActiveBinding> ActiveBindings { get; init; } = [];
    public IReadOnlyList<RandomSkillView> Skills { get; init; } = [];
}
public sealed record RandomActiveBinding(int Slot, RandomBuffView Card)
{
    public static string InputLabel(int slot) => slot switch
    {
        1 => "自选技能键",
        2 => "检视键",
        3 => "开麦键",
        _ => throw new ArgumentOutOfRangeException(nameof(slot)),
    };
}
public sealed record RandomSkillView(string Key, string Name, bool Available, string Status);
public sealed record RandomBlindView(uint CoveredTiles, string Distances);
public sealed record RandomAdminPlayerView(string SteamId, string Name, int Team, bool Connected,
    bool Participating, int Coupons, bool PurchasedThisRound, bool RerolledThisRound,
    bool ExchangedThisRound, IReadOnlyList<RandomBuffView> Owned)
{
    public bool IsBot { get; init; }
    public long Revision { get; init; }
    public int PerformanceCoupons { get; init; }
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
    RandomPlayerView? GetView(CCSPlayerController player);
    RandomBlindView? GetBlindView(CCSPlayerController player) => null;
    bool IsTigaWhite(CCSPlayerController player) => false;
    RandomAdminView? GetAdminView(CCSPlayerController administrator);
    GameModeResult Purchase(CCSPlayerController player, string key, long revision);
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
