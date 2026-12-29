using CaorenCup.Contracts.MatchRuntime;
using CaorenCupPlugin.MatchRuntime;
using CounterStrikeSharp.API;
using CaorenCup.Features;

namespace CaorenCupPlugin.Practice;

public enum PracticeStage { Inactive, Starting, Active, Stopping, PendingCleanup }

public enum PracticeSpawnSide { Terrorist, CounterTerrorist }

internal readonly record struct PracticeLineupTarget(
    object Session, string MapName, ulong SteamId, int UserId, uint ControllerHandle)
{
    internal bool IsCurrent(PracticeRuntime runtime, string map, ulong steamId, int? userId, uint handle) =>
        ReferenceEquals(Session, runtime.Session) && runtime.Stage == PracticeStage.Active
        && MapName == map && SteamId == steamId && UserId == userId && ControllerHandle == handle;
}

public sealed class PracticeRuntime
{
    private readonly MatchServerCvarScope _cvars;
    private readonly Action<string> _execute;
    private readonly MatchServerCvarScope _botSettings;

    internal object? Session { get; private set; }
    internal bool GodEnabled { get; private set; }
    internal bool ImpactsEnabled { get; private set; }
    internal bool TrajectoryEnabled { get; private set; }
    private readonly CaorenCup.Contracts.WarmupPlan _preparation =
        new([PrepareCommands], typeof(PracticeRuntime), typeof(PracticeLineupStore));

    private static void PrepareCommands()
    {
        _ = PracticeCommandParser.Parse("/rethrow");
        _ = PracticeCommandParser.Parse("/savenade preview");
        _ = PracticeCommandParser.Parse("/loadnade preview");
    }

    public PracticeRuntime() : this(ReadCurrentValue, Server.ExecuteCommand) {}

    public PracticeRuntime(Func<string, string, string> readCurrentValue, Action<string> execute)
    {
        _execute = execute ?? throw new ArgumentNullException(nameof(execute));
        _cvars = new MatchServerCvarScope(readCurrentValue, execute);
        _botSettings = new MatchServerCvarScope(readCurrentValue, execute);
    }

    internal bool KeepCheatsEnabled { get; init; } =
        Environment.GetEnvironmentVariable("CAOREN_KEEP_SV_CHEATS") == "1";

    public PracticeStage Stage { get; private set; }

    public string? MapName { get; private set; }

    public bool PendingCleanup => Stage is PracticeStage.PendingCleanup or PracticeStage.Stopping;

    public bool RequiresAuthority => Stage != PracticeStage.Inactive || !_cvars.IsReadyForNewMatch;

    public MatchCommandResult Start(string mapName, bool formalMatchActive, Func<bool>? applyPreset = null)
    {
        if (formalMatchActive) return new(false, "FORMAL_MATCH_ACTIVE", "正式比赛期间不能进入练习模式。");
        if (Stage == PracticeStage.Active) return new(true, "ALREADY_ACTIVE");
        if (Stage != PracticeStage.Inactive) return new(false, "PRACTICE_BUSY");
        if (!IsSafeMap(mapName)) return new(false, "INVALID_MAP", "练习地图名无效。");

        _preparation.PrepareImmediately();
        Stage = PracticeStage.Starting;
        try
        {
            // Older hosts without the shared mode lifecycle still need the standalone preset.
            if (applyPreset?.Invoke() != true) ApplyStandalonePreset();

            _execute("mp_warmup_end");
            _execute("mp_restartgame 1");
            MapName = mapName;
            Session = new object();
            ImpactsEnabled = TrajectoryEnabled = true;
            Stage = PracticeStage.Active;
            return new(true, "STARTED");
        }
        catch (Exception ex)
        {
            var restored = _cvars.TryRestoreAll(maxAttempts: 1);
            Stage = restored ? PracticeStage.Inactive : PracticeStage.PendingCleanup;
            MapName = restored ? null : mapName;
            return new(false, "START_FAILED", ex.Message);
        }
    }

    private void ApplyStandalonePreset()
    {
        // The cup server owns this switch. Even a failed start must not restore an old zero.
        if (KeepCheatsEnabled)
            _execute("sv_cheats 1");
        else
            _cvars.Set("sv_cheats", "1", "0");

        _cvars.Apply(
        [
            new("sv_infinite_ammo", "1", "0"),
            new("mp_roundtime", "60", "1.92"),
            new("mp_roundtime_defuse", "60", "1.92"),
            new("mp_buytime", "3600", "20"),
            new("mp_buy_anywhere", "1", "0"),
            new("mp_freezetime", "0", "15"),
            new("mp_autoteambalance", "0", "1"),
            new("mp_limitteams", "0", "2"),
            new("ammo_grenade_limit_total", "5", "4"),
            new("sv_grenade_trajectory_prac_pipreview", "1", "0"),
            new("sv_showimpacts", "1", "0"),
        ]);
    }

    public MatchCommandResult Stop()
    {
        if (!RequiresAuthority) return new(true, "ALREADY_INACTIVE");
        Session = null;
        Stage = PracticeStage.Stopping;
        // Undo cheat-protected commands before restoring sv_cheats.
        var restored = TryDisableGodMode() && _botSettings.TryRestoreAll(maxAttempts: 3)
            && _cvars.TryRestoreAll(maxAttempts: 3);
        if (!restored)
        {
            Stage = PracticeStage.PendingCleanup;
            return new(false, "CVAR_RESTORE_PENDING", "练习 CVar 尚未恢复完整。");
        }
        Stage = PracticeStage.Inactive;
        ImpactsEnabled = TrajectoryEnabled = false;
        MapName = null;
        return new(true, "STOPPED");
    }

    public MatchCommandResult RethrowLastGrenade() => ExecuteActive("sv_rethrow_last_grenade");

    public MatchCommandResult ClearGrenades()
    {
        var active = RequireActive();
        if (!active.Ok) return active;
        _execute("ent_fire smokegrenade_projectile kill");
        _execute("ent_fire molotov_projectile kill");
        _execute("ent_fire inferno kill");
        return new(true, "EXECUTED");
    }

    public MatchCommandResult AddBot(bool crouched)
    {
        var active = RequireActive();
        if (!active.Ok) return active;
        if (crouched || !_botSettings.IsReadyForNewMatch)
            _botSettings.Set("bot_crouch", crouched ? "1" : "0", "0");
        _execute("bot_add");
        return new(true, "EXECUTED");
    }

    public MatchCommandResult RemoveBots()
    {
        var result = ExecuteActive("bot_kick");
        if (result.Ok && !_botSettings.TryRestoreAll(maxAttempts: 3))
            return new(false, "BOT_RESTORE_PENDING", "已请求移除机器人，蹲下设置恢复失败，请重试。");
        return result;
    }

    public MatchCommandResult TeleportToSpawn(PracticeSpawnSide side) => ExecuteActive(
        side == PracticeSpawnSide.CounterTerrorist ? "setpos_player @me ct" : "setpos_player @me t");

    public MatchCommandResult SetGodMode(bool enabled)
    {
        var result = ExecuteActive($"god {(enabled ? 1 : 0)}");
        if (result.Ok) GodEnabled = enabled;
        return result;
    }

    private bool TryDisableGodMode()
    {
        if (!GodEnabled) return true;
        try
        {
            _execute("god 0");
            GodEnabled = false;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public MatchCommandResult SetImpacts(bool enabled)
    {
        var result = ExecuteActive($"sv_showimpacts {(enabled ? 1 : 0)}");
        if (result.Ok) ImpactsEnabled = enabled;
        return result;
    }

    public MatchCommandResult SetTrajectory(bool enabled)
    {
        var result = ExecuteActive($"sv_grenade_trajectory_prac_pipreview {(enabled ? 1 : 0)}");
        if (result.Ok) TrajectoryEnabled = enabled;
        return result;
    }

    private MatchCommandResult ExecuteActive(string command)
    {
        var active = RequireActive();
        if (!active.Ok) return active;
        _execute(command);
        return new(true, "EXECUTED");
    }

    private MatchCommandResult RequireActive() => Stage == PracticeStage.Active
        ? new(true, "OK")
        : new(false, "PRACTICE_INACTIVE", "练习模式尚未开启。");

    private static bool IsSafeMap(string mapName) =>
        !string.IsNullOrWhiteSpace(mapName)
        && mapName.StartsWith("de_", StringComparison.OrdinalIgnoreCase)
        && mapName.All(character => char.IsLetterOrDigit(character) || character == '_');

    private static string ReadCurrentValue(string name, string fallback)
    {
        try
        {
            var current = ManagedCvarScope.ReadCurrentValue(name);
            return RuntimeCvarValue.TryNormalizeSafeValue(current, out var normalized)
                ? normalized
                : fallback;
        }
        catch
        {
            return fallback;
        }
    }
}
