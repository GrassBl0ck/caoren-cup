using CounterStrikeSharp.API.Core.Capabilities;

namespace CaotaiCup.Contracts;

public sealed record CaotaiCupPreference(int Transparency = 10, int Volume = 100,
    bool MouseEffectEnabled = false, string MouseEffectColor = "blue")
{
    public string Seen290 { get; init; } = "";
    public CombatHudLayout? HudLayout { get; init; }
    public RandomDescriptionMode RandomDescription { get; init; }

    public CaotaiCupPreference Clamp() => this with
    {
        Seen290 = Seen290 ?? "",
        Transparency = Math.Clamp(Transparency, 0, 100), Volume = Math.Clamp(Volume, 0, 100),
        RandomDescription = Enum.IsDefined(RandomDescription) ? RandomDescription : RandomDescriptionMode.Detailed
    };
}

public interface ICaotaiCupPreferences
{
    CaotaiCupPreference Get(string steamId);
    void Set(string steamId, int? transparency = null, int? volume = null);
    // 任意冲突都使整个导入停止；旧文件由调用方备份，绝不删除。
    void ImportLegacy(IReadOnlyDictionary<string, CaotaiCupPreference> values);
}

public interface IGuidePreferences
{
    bool Seen(ulong steam, string mode, string feature = "start");
    bool Remember(ulong steam, string mode, string feature = "start");
    void ResetGuide(ulong steam, string mode);
}

public interface IRandomDescriptionPreferences
{
    void SetRandomDescription(string steamId, RandomDescriptionMode mode);
}

/// <summary>独立 capability，不改变现有 Core v1 接口，热重载时委托读取当前实例。</summary>
public static class CaotaiCupPreferencesAccess
{
    private static readonly PluginCapability<ICaotaiCupPreferences?> Capability = new("caotaicup:preferences:v1");
    private static ICaotaiCupPreferences? _current;
    private static bool _registered;
    public static void Publish(ICaotaiCupPreferences service)
    {
        if (_current != null && !ReferenceEquals(_current, service)) throw new InvalidOperationException("Another preferences service is active.");
        if (!_registered) { Capabilities.RegisterPluginCapability(Capability, () => _current); _registered = true; }
        _current = service;
    }
    public static void Withdraw(ICaotaiCupPreferences service) { if (ReferenceEquals(_current, service)) _current = null; }
    public static ICaotaiCupPreferences? TryGet() => _registered ? Capability.Get() : null;
}
