using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;

namespace CaotaiCup.Contracts;

/// <summary>玩法提供个人参数，现有娱乐模块继续负责实际效果。</summary>
public sealed record CaotaiCupPlayerEffects(
    string Identity, int Round, int ExtraJumps = 0, int ExtraJumpsUsed = 0,
    float FireScale = 1, float SwitchSpeedPercent = 100, float FireSpeedPercent = 100,
    float MovePenaltyMultiplier = 1, float RecoilMultiplier = 1, float TagReduction = 0)
{
    public bool NoSpread { get; init; }
    public float AirPenaltyMultiplier { get; init; } = 1;
    public float SniperPenaltyMultiplier { get; init; } = 1;
}

public interface ICaotaiCupPlayerEffectsSource
{
    CaotaiCupPlayerEffects? GetEffects(CCSPlayerController player);
    void ReportExtraJumpsUsed(CCSPlayerController player, int used);
    void ApplyTagging(CCSPlayerController player, Func<float, float> adjust);
}

public static class CaotaiCupPlayerEffectsAccess
{
    private static readonly PluginCapability<ICaotaiCupPlayerEffectsSource?> Capability = new("caotaicup:player-effects:v1");
    private static ICaotaiCupPlayerEffectsSource? _current;
    private static ICaotaiCupPlayerEffectsSource? _round;
    private static bool _registered;
    private static object? _consumer;
    public static bool ConsumerAvailable => _consumer is not null;

    public static void RegisterConsumer(object owner) => _consumer = owner;
    public static void UnregisterConsumer(object owner)
    {
        if (ReferenceEquals(_consumer, owner)) _consumer = null;
    }

    public static void Publish(ICaotaiCupPlayerEffectsSource source)
    {
        _current = source;
        Register();
    }

    public static void BeginRound(ICaotaiCupPlayerEffectsSource source)
    {
        _round = source;
        Register();
    }

    private static void Register()
    {
        if (_registered) return;
        Capabilities.RegisterPluginCapability(Capability, () => _round ?? _current);
        _registered = true;
    }

    public static void Withdraw(ICaotaiCupPlayerEffectsSource source)
    {
        if (ReferenceEquals(_round, source)) _round = null;
        if (ReferenceEquals(_current, source)) _current = null;
    }

    public static ICaotaiCupPlayerEffectsSource? TryGet() => _registered ? Capability.Get() : null;
    public static CaotaiCupPlayerEffects? Get(CCSPlayerController player) => TryGet()?.GetEffects(player);
}
