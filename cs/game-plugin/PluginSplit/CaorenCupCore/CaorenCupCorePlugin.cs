using CaorenCup.Contracts;
using CaorenCup.Contracts.MatchRuntime;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Timers;
using CaorenCup.Features;
using Microsoft.Extensions.Logging;

namespace CaorenCup.Core;

/// <summary>拆分第一阶段的最小核心插件；玩法及旧命令仍在原插件中。</summary>
public sealed partial class CaorenCupCorePlugin : BasePlugin, ICaorenCupCoreApi, ICaorenCupMatchAdministration, ICaorenCupFormalMatch, ICaorenCupFirstRoundGuide
{
    public override string ModuleName => "CaorenCup Core";
    public override string ModuleVersion => "2.8.12";
    public override string ModuleAuthor => "Graslock + AI";
    public int ContractVersion => CaorenCupCoreAccess.CurrentContractVersion;
    private CaorenCupConfigStore _configStore = null!;
    public CaorenCupConfig Config => _configStore.Config;
    public ManagedCvarScope ManagedCvars { get; private set; } = new();
    public ICaorenCupGameModeRuntime GameModes { get; private set; } = null!;
    public FormalMatchRuntime FormalMatch { get; } = new(new CounterStrikeMatchRuntimeHost(), useServerAuthority: true);
    public string LegacyConfigPath => _configStore.LegacyConfigPath;
    public string ModulesDirectory => _configStore.ModulesDirectory;
    private PlayerPreferenceStore _preferences = null!;

    public override void Load(bool hotReload)
    {
        string groupDirectory = Directory.GetParent(ModuleDirectory)?.FullName ?? ModuleDirectory;
        _configStore = new CaorenCupConfigStore(groupDirectory);
        CaorenCupRuntimeState? retained = hotReload
            ? CaorenCupCoreAccess.GetRetainedRuntimeState()
            : null;
        if (retained is null)
        {
            try
            {
                _configStore.Load();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[草人杯] Fatal config load error; using defaults: {ex.Message}");
                _configStore.UseDefaults();
            }
            CaorenCupCoreAccess.RetainRuntimeState(
                new CaorenCupRuntimeState(Config, ManagedCvars));
        }
        else
        {
            _configStore.AttachExisting(retained.Config);
            ManagedCvars = retained.ManagedCvars;
        }
        GameModes = new GameModeRuntime(
            ManagedCvars,
            (seconds, callback) => AddTimer(seconds, callback),
            ExecuteModeCommand,
            () => CounterStrikeSharp.API.Server.MapName,
            message => CaorenCupChat.PrintToChatAll(message),
            ResetFeaturesForWarmup)
        {
            LogWarmup = note => Logger.LogInformation("{WarmupStatus}", note),
            ReadWarmupCvar = ManagedCvarScope.ReadCurrentValue,
            // Native exec expands in the engine command buffer, after the caller returns.
            AfterNativePreset = action => AddTimer(.1f, action),
            AfterHostedMatch = Server.NextWorldUpdate
        };
        var runtime = (GameModeRuntime)GameModes;
        var configDirectory = Path.GetDirectoryName(CommonTeamIntro.ConfigPath)!;
        runtime.Layers.Load = file => ModeCvarLayers.ReadConfig(configDirectory, file);
        runtime.Layers.Read = ManagedCvarScope.ReadCurrentValue;
        runtime.Layers.Warn = message => Logger.LogWarning("{ModeCvarMismatch}", message);
        // Two world updates may run before a buffered exec drains on a long frame.
        // Read back after the startup commands; never force values over an admin edit.
        runtime.Layers.AfterCommands = action => AddTimer(.25f, action, TimerFlags.STOP_ON_MAPCHANGE);
        RegisterListener<Listeners.OnMapEnd>(runtime.OnMapEnd);
        CaorenCupCoreAccess.Publish(this);
        _preferences = new PlayerPreferenceStore(Path.Combine(ModuleDirectory, "data", "player-preferences.json"));
        CaorenCupPreferencesAccess.Publish(_preferences);
        RegisterListener<Listeners.OnMapStart>(_ =>
        {
            ApplyWaitingBotPolicy();
            ScheduleMapSetup();
            Server.NextWorldUpdate(runtime.OnMapStart);
        });
        RegisterMatchZyPracticeStateListeners();
        ScheduleMapSetup();
        if (!CoreConfig.PublicChatTrigger.Contains(".") || CoreConfig.SilentChatTrigger.Contains(".") ||
            !CoreConfig.SilentChatTrigger.Contains("/"))
            Logger.LogWarning("请检查 CounterStrikeSharp configs/core.json：PublicChatTrigger 应包含英文句点，SilentChatTrigger 应包含 / 且不包含句点。修改后重启实例。");
        RegisterCoreCommands();
        RegisterGameModePauseCommands();
        RegisterFirstRoundGuide();
        AddTimer(1f, () => runtime.RepairWaitingModeRegistration(), TimerFlags.REPEAT);
        RegisterEventHandler<EventRoundPrestart>((_, _) =>
        {
            runtime.Layers.CaptureRoundVoice();
            return HookResult.Continue;
        }, HookMode.Pre);
        RegisterEventHandler<EventRoundStart>(ConfirmEngineRoundRestore, HookMode.Pre);
        RegisterEventHandler<EventRoundStart>((_, _) =>
        {
            runtime.Layers.RestoreRoundVoice();
            return HookResult.Continue;
        }, HookMode.Post);
        RegisterRadarTeammateColors();
    }

    public override void OnAllPluginsLoaded(bool hotReload)
    {
        ApplyWaitingBotPolicy();
        Server.NextWorldUpdate(() => (GameModes as GameModeRuntime)?.StartDefaultWaitingMode());
    }

    internal static void ExecuteModeCommand(string command) => ModeBotCleanup.Execute(command);

    private void ApplyWaitingBotPolicy()
    {
        if (GameModes is not GameModeRuntime { SuppressAutomaticBots: true }) return;
        // The stock game type config can set a positive quota before waiting mode is reapplied.
        ModeBotCleanup.ApplyStartupPolicy(
            () => CounterStrikeSharp.API.Modules.Cvars.ConVar<int>.Find("bot_quota")?.Value,
            ExecuteModeCommand,
            reason => Logger.LogWarning("启动时暂未清理机器人，等人模式将重试：{Reason}", reason));
    }

    private void ScheduleMapSetup()
    {
        AddTimer(0.25f, () =>
        {
            // Only suppress the old auto-start on servers that still load the legacy plugin.
            if (CaorenCupPracticeState.IsLegacyMatchZyLoaded) Server.ExecuteCommand("matchzy_autostart_mode 0");
        }, TimerFlags.STOP_ON_MAPCHANGE);
    }

    public override void Unload(bool hotReload)
    {
        ClearCorePause(resumeMatch: OwnsPauseCommands);
        (GameModes as GameModeRuntime)?.Dispose();
        if (FormalMatch.RequiresAuthority)
        {
            try
            {
                var result = FormalMatch.Cleanup("core unload");
                if (!result.Ok) Console.Error.WriteLine($"[草人杯] {result.Message}");
            }
            catch (Exception ex) { Console.Error.WriteLine($"[草人杯] 正式比赛清理失败：{ex.Message}"); }
            finally { CaorenCupMatchAuthority.Release(FormalMatch); }
        }
        UnregisterMatchZyPracticeStateListeners();
        CaorenCupPreferencesAccess.Withdraw(_preferences);
        CaorenCupCoreAccess.Withdraw(this);
    }

    // Only synchronous callbacks of this instance's reset share a pending
    // save. Other threads and other Core instances continue saving normally.
    [ThreadStatic]
    private static Dictionary<CaorenCupCorePlugin, bool>? _resetSaves;

    internal void BatchResetSaves(Action reset)
    {
        var active = _resetSaves ??= new(ReferenceEqualityComparer.Instance);
        if (!active.TryAdd(this, false))
        {
            reset();
            return;
        }
        try
        {
            reset();
        }
        finally
        {
            // Honor any request made before an early exit. Clear the marker
            // first so the final synchronous save cannot defer itself.
            active.Remove(this, out var requested);
            if (active.Count == 0) _resetSaves = null;
            if (requested) SaveConfig();
        }
    }

    public void SaveConfig()
    {
        if (_resetSaves is { } active && active.ContainsKey(this))
        {
            active[this] = true;
            return;
        }
        try
        {
            _configStore.Save();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[草人杯] Failed to save config: {ex.Message}");
        }
    }
}
