using System.Globalization;
using CaotaiCup.Contracts;

namespace CaorenDuel;

internal enum DuelStage
{
    Pistol,
    Rifle,
    Sniper
}

internal enum DuelPreferredWeaponSlot
{
    Primary,
    Secondary
}

internal sealed record DuelLoadoutRule(
    IReadOnlySet<string> AllowedFirearms,
    string PreferredWeapon,
    DuelPreferredWeaponSlot PreferredSlot);

internal sealed record DuelPlayerLoadoutInput(string SteamId, string Primary, string Secondary);

internal sealed record DuelSteamBoundLoadoutPlan(
    string SteamId,
    string Primary,
    string Secondary,
    DuelLoadoutRule Rule);

internal sealed record DuelCvarSetting(string Name, string Value, string Fallback);

/// <summary>
/// 一次延迟发装/选枪回调的归属快照。回调必须同时匹配当前回合、生成号和玩家身份，
/// 避免上一回合、上一次生命或已结束比赛的计时器继续操作新状态。
/// </summary>
internal sealed record DuelLoadoutCallback(
    int Generation,
    int Round,
    ulong SteamId,
    uint PawnHandle,
    int Team,
    uint ControllerHandle,
    int Slot);

internal readonly record struct DuelLoadoutCallbackContext(
    int ScheduledGeneration,
    int CurrentGeneration,
    int ScheduledRound,
    int CurrentRound,
    bool IsUnloading,
    bool DuelModeEnabled,
    bool PlayerValid,
    bool PawnAlive,
    ulong ScheduledSteamId,
    ulong CurrentSteamId,
    uint ScheduledPawnHandle,
    uint CurrentPawnHandle,
    int ScheduledTeam,
    int CurrentTeam,
    uint ScheduledControllerHandle,
    uint CurrentControllerHandle);

/// <summary>
/// 单次发装后的默认持枪选择。每个发装计划只允许发出一次选择指令；
/// 玩家随后主动切刀、副武器或投掷物时，不再有第二次回调把选择抢回来。
/// </summary>
internal sealed class DuelPreferredWeaponSelection
{
    private bool _issued;

    public bool Issued => _issued;

    public bool TryIssue(string? activeWeapon, DuelLoadoutRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (_issued) return false;
        _issued = true;
        return !string.Equals(activeWeapon, rule.PreferredWeapon, StringComparison.OrdinalIgnoreCase);
    }
}

internal static class DuelRuntimePolicy
{
    internal static void QueuePrimary(Dictionary<string, string> pending,
        Dictionary<string, PendingAwpRequest> requests, string steamId, string weapon)
    {
        requests.Remove(steamId);
        pending[steamId] = weapon;
    }

    // Preserve the current stage's restrictions, but never promise a weapon
    // that the next round cannot equip.
    internal static DuelStage? SelectionStage(DuelGameConfig config, int round)
    {
        // Activation precedes the first round event; initial loadouts have not been applied yet.
        if (round == 0)
        {
            if (config.PistolRounds > 0) return DuelStage.Pistol;
            return config.RifleRounds > 0 ? DuelStage.Rifle : DuelStage.Sniper;
        }
        if (round >= config.TotalRounds) return null;
        if (round >= config.PistolRounds + config.RifleRounds) return DuelStage.Sniper;
        return round <= config.PistolRounds ? DuelStage.Pistol : DuelStage.Rifle;
    }

    private static readonly HashSet<string> NonFirearmWeapons = new(StringComparer.OrdinalIgnoreCase)
    {
        "weapon_bayonet",
        "weapon_breachcharge",
        "weapon_bumpmine",
        "weapon_c4",
        "weapon_decoy",
        "weapon_diversion",
        "weapon_firebomb",
        "weapon_fists",
        "weapon_flashbang",
        "weapon_frag_grenade",
        "weapon_healthshot",
        "weapon_hegrenade",
        "weapon_incgrenade",
        "weapon_molotov",
        "weapon_shield",
        "weapon_smokegrenade",
        "weapon_snowball",
        "weapon_tagrenade",
        "weapon_tripwirefire"
    };

    public static DuelLoadoutRule BuildLoadoutRule(DuelStage stage, string? primary, string? secondary)
    {
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (IsFirearm(primary)) allowed.Add(primary!);
        if (IsFirearm(secondary)) allowed.Add(secondary!);

        var preferred = stage == DuelStage.Pistol ? secondary : primary;
        if (!IsFirearm(preferred))
        {
            throw new InvalidOperationException("Duel stage has no preferred firearm.");
        }

        return new DuelLoadoutRule(
            allowed,
            preferred!,
            stage == DuelStage.Pistol
                ? DuelPreferredWeaponSlot.Secondary
                : DuelPreferredWeaponSlot.Primary);
    }

    public static IReadOnlyDictionary<string, DuelSteamBoundLoadoutPlan> BuildSteamBoundLoadoutPlans(
        DuelStage stage,
        IEnumerable<DuelPlayerLoadoutInput> inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        var plans = new Dictionary<string, DuelSteamBoundLoadoutPlan>(StringComparer.Ordinal);
        foreach (var input in inputs)
        {
            if (string.IsNullOrWhiteSpace(input.SteamId))
            {
                throw new ArgumentException("Duel loadout SteamID cannot be empty.", nameof(inputs));
            }

            var plan = new DuelSteamBoundLoadoutPlan(
                input.SteamId,
                input.Primary,
                input.Secondary,
                BuildLoadoutRule(stage, input.Primary, input.Secondary));
            if (!plans.TryAdd(input.SteamId, plan))
            {
                throw new ArgumentException($"Duplicate duel loadout SteamID: {input.SteamId}", nameof(inputs));
            }
        }

        return plans;
    }

    public static bool IsFirearm(string? designerName)
    {
        if (string.IsNullOrWhiteSpace(designerName)) return false;
        if (!designerName.StartsWith("weapon_", StringComparison.OrdinalIgnoreCase)) return false;
        if (designerName.StartsWith("weapon_knife", StringComparison.OrdinalIgnoreCase)) return false;
        return !NonFirearmWeapons.Contains(designerName);
    }

    public static bool ShouldBlockDrop(string? designerName) => IsFirearm(designerName);

    public static bool CanApplyDuelLoadoutCallback(DuelLoadoutCallbackContext context)
    {
        if (context.IsUnloading || !context.DuelModeEnabled) return false;
        if (!context.PlayerValid || !context.PawnAlive) return false;
        if (context.ScheduledGeneration != context.CurrentGeneration) return false;
        if (context.ScheduledRound != context.CurrentRound) return false;
        if (context.ScheduledSteamId == 0 || context.ScheduledSteamId != context.CurrentSteamId) return false;
        if (context.ScheduledPawnHandle is 0 or uint.MaxValue || context.ScheduledPawnHandle != context.CurrentPawnHandle) return false;
        if (context.ScheduledControllerHandle is 0 or uint.MaxValue || context.ScheduledControllerHandle != context.CurrentControllerHandle) return false;
        return context.ScheduledTeam is 2 or 3 && context.ScheduledTeam == context.CurrentTeam;
    }

    public static bool CanActivateRuntime(bool cvarScopeReady, bool duelRuntimeActive) =>
        cvarScopeReady || duelRuntimeActive;

    public static int EngineRoundLimit(int configuredTotalRounds)
    {
        if (configuredTotalRounds < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(configuredTotalRounds));
        }

        return configuredTotalRounds;
    }

    private static readonly Lazy<DuelCvarSetting[]> Defaults = new(() =>
    {
        using var stream = typeof(DuelRuntimePolicy).Assembly.GetManifestResourceStream("default_duel.cfg")
            ?? throw new InvalidOperationException("Missing default_duel.cfg.");
        using var reader = new StreamReader(stream);
        var settings = new List<DuelCvarSetting>();
        while (reader.ReadLine() is { } line)
        {
            var text = line.Split("//", 2)[0].Trim();
            if (text.Length == 0) continue;
            var parts = text.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2 || !parts[0].StartsWith("mp_", StringComparison.Ordinal)
                || !parts[0].All(c => char.IsAsciiLetterOrDigit(c) || c == '_')
                || !DuelServerCvarScope.TryNormalizeSafeValue(parts[1], out var value))
                throw new InvalidOperationException($"Invalid default_duel.cfg entry: {text}");
            // If the server value cannot be read, do not carry zero freeze time into the next mode.
            var fallback = parts[0] == "mp_freezetime" ? "15" : value;
            settings.Add(new(parts[0], value, fallback));
        }
        return settings.ToArray();
    });

    internal static IReadOnlyList<DuelCvarSetting> BuildWarmupCvarPlan(int seconds) =>
        Defaults.Value.Select(item => item.Name == "mp_warmuptime"
            ? item with { Value = seconds.ToString(CultureInfo.InvariantCulture) } : item).ToArray();

    internal static IReadOnlyList<GameModeCvarDefinition> DescribeCvars() => Defaults.Value
        .Concat(BuildCvarPlan(new DuelGameConfig())).GroupBy(cvar => cvar.Name).Select(group => group.Last())
        .Select(cvar => new GameModeCvarDefinition(cvar.Name,
            cvar.Name.Contains("roundtime", StringComparison.Ordinal) ? GameModeCvarType.Decimal : GameModeCvarType.Integer,
            cvar.Value, WebEditable: false, GameEditable: false)).ToArray();

    public static IReadOnlyList<DuelCvarSetting> BuildCvarPlan(DuelGameConfig config)
    {
        return BuildCvarPlan(config, EngineRoundLimit(config.TotalRounds), includeNativePostMatch: true);
    }

    internal static IReadOnlyList<DuelCvarSetting> BuildWebManagedCvarPlan(DuelGameConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return BuildCvarPlan(config, checked(config.TotalRounds + 1), includeNativePostMatch: false);
    }

    private static IReadOnlyList<DuelCvarSetting> BuildCvarPlan(
        DuelGameConfig config,
        int engineRoundLimit,
        bool includeNativePostMatch)
    {
        ArgumentNullException.ThrowIfNull(config);
        var settings = new List<DuelCvarSetting>
        {
            new("mp_maxrounds", engineRoundLimit.ToString(CultureInfo.InvariantCulture), "24"),
            new("mp_winlimit", "0", "0"),
            new("mp_match_can_clinch", "0", "1"),
            new("mp_roundtime", config.RoundTimeMinutes.ToString("0.##", CultureInfo.InvariantCulture), "1.92"),
            new("mp_roundtime_defuse", config.RoundTimeMinutes.ToString("0.##", CultureInfo.InvariantCulture), "1.92"),
            new("mp_roundtime_hostage", config.RoundTimeMinutes.ToString("0.##", CultureInfo.InvariantCulture), "1.92"),
            Defaults.Value.Single(setting => setting.Name == "mp_freezetime"),
            new("mp_round_restart_delay", "2", "7"),
            new("mp_free_armor", "0", "0"),
            new("mp_halftime", "0", "1"),
            new("mp_autoteambalance", "0", "1"),
            new("mp_limitteams", "0", "2"),
            new("mp_weapons_allow_map_placed", "0", "1"),
            new("mp_death_drop_gun", "0", "1"),
            new("sv_showimpacts", "0", "0"),
            new("sv_showimpacts_time", "0", "4")
        };

        if (includeNativePostMatch)
        {
            settings.Add(new("mp_overtime_enable", "0", "1"));
            settings.Add(new("mp_endmatch_votenextmap", "0", "1"));
            settings.Add(new("mp_match_end_restart", "1", "0"));
        }

        return settings;
    }
}
