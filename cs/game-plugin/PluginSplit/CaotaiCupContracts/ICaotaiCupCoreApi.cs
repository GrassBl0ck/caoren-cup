using CounterStrikeSharp.API.Core.Capabilities;
using CaotaiCup.Features;

namespace CaotaiCup.Contracts;

/// <summary>跨插件共享的最小契约。后续能力必须保持版本兼容。</summary>
public interface ICaotaiCupCoreApi
{
    int ContractVersion { get; }
    CaotaiCupConfig Config { get; }
    ManagedCvarScope ManagedCvars { get; }
    string LegacyConfigPath { get; }
    string ModulesDirectory { get; }
    void SaveConfig();
    ICaotaiCupGameModeRuntime GameModes { get; }
}

/// <summary>Core 热重载时保留模块配置对象与已托管的 CVar 状态。</summary>
public sealed record CaotaiCupRuntimeState(
    CaotaiCupConfig Config,
    ManagedCvarScope ManagedCvars);

/// <summary>
/// 共享契约程序集持有稳定的供应者，避免插件热重载后 Capability
/// 留下指向旧插件实例的委托。
/// </summary>
public static class CaotaiCupCoreAccess
{
    public const int CurrentContractVersion = 2;
    private static readonly object Gate = new();
    private static readonly PluginCapability<ICaotaiCupCoreApi?> Capability = new("caotaicup:core:v1");
    private static ICaotaiCupCoreApi? _current;
    private static bool _registered;
    private static CaotaiCupRuntimeState? _runtimeState;

    public static CaotaiCupRuntimeState? GetRetainedRuntimeState()
    {
        lock (Gate) return _runtimeState;
    }

    public static void RetainRuntimeState(CaotaiCupRuntimeState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        lock (Gate) _runtimeState = state;
    }

    public static void Publish(ICaotaiCupCoreApi core)
    {
        ArgumentNullException.ThrowIfNull(core);
        if (core.ContractVersion != CurrentContractVersion)
            throw new ArgumentException("CaotaiCup Core contract version mismatch.", nameof(core));

        lock (Gate)
        {
            if (_current is not null && !ReferenceEquals(_current, core))
                throw new InvalidOperationException("Another CaotaiCup Core is already active.");

            if (!_registered)
            {
                Capabilities.RegisterPluginCapability(Capability, () => _current);
                _registered = true;
            }

            _current = core;
        }
    }

    public static void Withdraw(ICaotaiCupCoreApi core)
    {
        lock (Gate)
        {
            if (ReferenceEquals(_current, core))
                _current = null;
        }
    }

    public static ICaotaiCupCoreApi? TryGet()
    {
        lock (Gate)
        {
            // 未注册供应者时不调用 Capability.Get()，避免 KeyNotFoundException。
            return _registered ? Capability.Get() : null;
        }
    }
}
