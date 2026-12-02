using CaorenCup.Contracts;

namespace CaorenCup.Core;

internal static class ModificationDirectory
{
    // Keep the same directory order as the command refactor. Use each installed module's
    // own usage text so commands on this server never advertise a newer set of arguments.
    private static readonly string[] Keys =
    [
        "FireHealFeature", "BleedFeature", "KillHealFeature", "OneHpFeature",
        "LhImmFeature", "HeadSizeFeature", "FriendsVineFeature", "DoubleJumpFeature",
        "MovementRulesFeature", "DamageFeature", "FriendlyFireFeature", "IncDmgFeature",
        "ModifierFeature", "ArmorFeature", "AmmoFeature", "SmokeFeature",
        "EspFeature", "KbFeature", "BladeAuraFeature", "WeaponSpeedFeature",
        "AccuracyFeature", "LoadoutFeature", "MoneyFeature", "PresetFeature",
    ];

    internal static IEnumerable<string> Render(IReadOnlyList<CaorenCupModuleDescriptor> modules)
    {
        yield return "=== 草台杯 规则与效果 ===";
        var byKey = modules.ToDictionary(module => module.Key, StringComparer.OrdinalIgnoreCase);
        foreach (var key in Keys)
            if (byKey.TryGetValue(key, out var module))
                yield return CaorenCupChat.StripChatColors(module.Help()).Trim();
        yield return "/hpcap <最小血量> <最大血量>：设置模块血量上下限";
    }
}
