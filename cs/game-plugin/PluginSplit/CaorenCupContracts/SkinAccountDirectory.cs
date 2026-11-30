using CounterStrikeSharp.API.Core.Capabilities;

namespace CaorenCup.Contracts;

// The capability uses only framework types so WeaponPaints can still run as a standalone plugin.
public static class SkinAccountDirectory
{
    private static readonly PluginCapability<Func<ulong, (bool Known, string? IdentityId)>?> Capability =
        new("caorencup:skin-account:v1");
    private static Func<ulong, (bool Known, string? IdentityId)>? _lookup;
    private static bool _registered;

    public static void Publish(Func<ulong, (bool Known, string? IdentityId)> lookup)
    {
        _lookup = lookup;
        if (_registered) return;
        Capabilities.RegisterPluginCapability(Capability, () => _lookup);
        _registered = true;
    }

    public static void Clear(Func<ulong, (bool Known, string? IdentityId)> lookup)
    {
        if (_lookup == lookup) _lookup = null;
    }

    public static (bool Known, string? IdentityId) Resolve(ulong steamId) =>
        Capability.Get()?.Invoke(steamId) ?? (false, null);
}
