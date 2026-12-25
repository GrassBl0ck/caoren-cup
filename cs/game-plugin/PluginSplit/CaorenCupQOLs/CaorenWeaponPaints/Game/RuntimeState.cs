using System.Collections.Concurrent;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Memory.DynamicFunctions;
using CounterStrikeSharp.API.Modules.Utils;

namespace CaorenCup.WeaponPaints;

public partial class CaorenWeaponPaintsPlugin
{
    internal static CaorenWeaponPaintsPlugin Instance { get; private set; } = null!;
    internal static CaorenWeaponPaintsConfig _config { get; private set; } = new();

    internal static readonly ConcurrentDictionary<int, ConcurrentDictionary<CsTeam, string>> GPlayersKnife = new();
    internal static readonly ConcurrentDictionary<int, ConcurrentDictionary<CsTeam, ushort>> GPlayersGlove = new();
    internal static readonly ConcurrentDictionary<int, ConcurrentDictionary<CsTeam, ushort>> GPlayersMusic = new();
    internal static readonly ConcurrentDictionary<int, ConcurrentDictionary<CsTeam, ushort>> GPlayersPin = new();
    internal static readonly ConcurrentDictionary<int, (string? CT, string? T)> GPlayersAgent = new();
    internal static readonly ConcurrentDictionary<int, ConcurrentDictionary<CsTeam, ConcurrentDictionary<int, WeaponInfo>>> GPlayerWeaponsInfo = new();

    private static MemoryFunctionVoid<nint, string, float>? _attributeSetter;
    private static MemoryFunctionVoid<nint, string, float> CAttributeListSetOrAddAttributeValueByName =>
        _attributeSetter ??= new MemoryFunctionVoid<nint, string, float>(
            GameData.GetSignature("CAttributeList_SetOrAddAttributeValueByName"));

    private static readonly Dictionary<string, ushort> WeaponDefIndexByName = new(StringComparer.Ordinal)
    {
        ["weapon_deagle"] = 1, ["weapon_elite"] = 2, ["weapon_fiveseven"] = 3, ["weapon_glock"] = 4,
        ["weapon_ak47"] = 7, ["weapon_aug"] = 8, ["weapon_awp"] = 9, ["weapon_famas"] = 10,
        ["weapon_g3sg1"] = 11, ["weapon_galilar"] = 13, ["weapon_m249"] = 14, ["weapon_m4a1"] = 16,
        ["weapon_mac10"] = 17, ["weapon_p90"] = 19, ["weapon_mp5sd"] = 23, ["weapon_ump45"] = 24,
        ["weapon_xm1014"] = 25, ["weapon_bizon"] = 26, ["weapon_mag7"] = 27, ["weapon_negev"] = 28,
        ["weapon_sawedoff"] = 29, ["weapon_tec9"] = 30, ["weapon_taser"] = 31, ["weapon_hkp2000"] = 32,
        ["weapon_mp7"] = 33, ["weapon_mp9"] = 34, ["weapon_nova"] = 35, ["weapon_p250"] = 36,
        ["weapon_scar20"] = 38, ["weapon_sg556"] = 39, ["weapon_ssg08"] = 40, ["weapon_m4a1_silencer"] = 60,
        ["weapon_usp_silencer"] = 61, ["weapon_cz75a"] = 63, ["weapon_revolver"] = 64,
        ["weapon_bayonet"] = 500, ["weapon_knife_css"] = 503, ["weapon_knife_flip"] = 505,
        ["weapon_knife_gut"] = 506, ["weapon_knife_karambit"] = 507, ["weapon_knife_m9_bayonet"] = 508,
        ["weapon_knife_tactical"] = 509, ["weapon_knife_falchion"] = 512, ["weapon_knife_survival_bowie"] = 514,
        ["weapon_knife_butterfly"] = 515, ["weapon_knife_push"] = 516, ["weapon_knife_cord"] = 517,
        ["weapon_knife_canis"] = 518, ["weapon_knife_ursus"] = 519, ["weapon_knife_gypsy_jackknife"] = 520,
        ["weapon_knife_outdoor"] = 521, ["weapon_knife_stiletto"] = 522, ["weapon_knife_widowmaker"] = 523,
        ["weapon_knife_skeleton"] = 525, ["weapon_knife_kukri"] = 526
    };

    private const ulong MinimumCustomItemId = 65578;
    private readonly ConcurrentDictionary<int, ConcurrentDictionary<int, float>> _temporaryPlayerWeaponWear = new();
    private ulong _nextItemId = MinimumCustomItemId;
    private int _fadeSeed;
    private bool _gBCommandsAllowed = true;

    internal static void SetInstance(CaorenWeaponPaintsPlugin instance, CaorenWeaponPaintsConfig config)
    {
        Instance = instance;
        _config = config;
    }

    internal static void ClearRuntimeState()
    {
        GPlayersKnife.Clear();
        GPlayersGlove.Clear();
        GPlayersMusic.Clear();
        GPlayersPin.Clear();
        GPlayersAgent.Clear();
        GPlayerWeaponsInfo.Clear();
    }
}

internal static class WeaponPaintsUtility
{
    internal static bool IsPlayerValid(CCSPlayerController? player)
    {
        return player is { IsValid: true, IsBot: false, IsHLTV: false, UserId: not null };
    }
}
