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
    public override string ModuleVersion => "2.3.0";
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
            command => CounterStrikeSharp.API.Server.ExecuteCommand(command),
            () => CounterStrikeSharp.API.Server.MapName,
            message => CaorenCupChat.PrintToChatAll(message),
            ResetFeaturesForWarmup)
        {
            LogWarmup = note => Logger.LogInformation("{WarmupStatus}", note),
            ApplySharedIntro = ApplySharedIntro,
            ApplyTeamDamagePolicy = ApplyTeamDamagePolicy,
            ReadWarmupCvar = ManagedCvarScope.ReadCurrentValue,
            // Native exec expands in the engine command buffer, after the caller returns.
            AfterNativePreset = action => AddTimer(.1f, action),
            AfterHostedMatch = Server.NextWorldUpdate
        };
        RegisterListener<Listeners.OnMapEnd>(() => ((GameModeRuntime)GameModes).InterruptWarmupOnMapEnd());
        CaorenCupCoreAccess.Publish(this);
        _preferences = new PlayerPreferenceStore(Path.Combine(ModuleDirectory, "data", "player-preferences.json"));
        CaorenCupPreferencesAccess.Publish(_preferences);
        RegisterListener<Listeners.OnMapStart>(_ =>
        {
            ApplyWaitingBotPolicy();
            ScheduleMapSetup();
            Server.NextWorldUpdate(() => (GameModes as GameModeRuntime)?.ReapplyWaitingModeAfterMapChange());
        });
        RegisterListener<Listeners.OnServerHibernationUpdate>(_ => Server.NextWorldUpdate(ApplySharedIntro));
        RegisterMatchZyPracticeStateListeners();
        ScheduleMapSetup();
        if (!CoreConfig.PublicChatTrigger.Contains(".") || CoreConfig.SilentChatTrigger.Contains(".") ||
            !CoreConfig.SilentChatTrigger.Contains("/"))
            Logger.LogWarning("请检查 CounterStrikeSharp configs/core.json：PublicChatTrigger 应包含英文句点，SilentChatTrigger 应包含 / 且不包含句点。修改后重启实例。");
        RegisterCoreCommands();
        RegisterGameModePauseCommands();
        RegisterFirstRoundGuide();
        AddTimer(1f, () =>
        {
            ApplyTeamDamagePolicy();
            (GameModes as GameModeRuntime)?.RepairWaitingModeRegistration();
        }, TimerFlags.REPEAT);
        RegisterEventHandler<EventRoundPrestart>((_, _) =>
        {
            ApplyWaitingBotPolicy();
            return HookResult.Continue;
        }, HookMode.Pre);
        RegisterEventHandler<EventRoundStart>(ConfirmEngineRoundRestore, HookMode.Pre);
        RegisterEventHandler<EventRoundStart>((_, _) =>
        {
            ApplyTeamDamagePolicy();
            return HookResult.Continue;
        }, HookMode.Pre);
        RegisterRadarTeammateColors();
    }

    public override void OnAllPluginsLoaded(bool hotReload)
    {
        ApplyWaitingBotPolicy();
        Server.NextWorldUpdate(() => (GameModes as GameModeRuntime)?.StartDefaultWaitingMode());
    }

    private void ApplyWaitingBotPolicy()
    {
        if (GameModes is not GameModeRuntime { SuppressAutomaticBots: true }) return;
        // The stock game type config can set a positive quota before waiting mode is reapplied.
        var quota = CounterStrikeSharp.API.Modules.Cvars.ConVar<int>.Find("bot_quota");
        if (quota?.Value > 0) quota.Value = 0;
    }


    private void ApplySharedIntro()
    {
        try { CommonTeamIntro.Apply(); }
        catch (Exception ex) { Logger.LogWarning(ex, "Could not apply the shared team intro settings."); }
    }

    private void ScheduleMapSetup()
    {
        // A simulation timer can remain suspended until the first player joins.
        // Apply lineup policy in a world update, even on an empty, hibernating server.
        Server.NextWorldUpdate(ApplySharedIntro);
        Server.NextWorldUpdate(ApplyTeamDamagePolicy);
        AddTimer(0.25f, () =>
        {
            // Only suppress the old auto-start on servers that still load the legacy plugin.
            if (CaorenCupPracticeState.IsLegacyMatchZyLoaded) Server.ExecuteCommand("matchzy_autostart_mode 0");
        }, TimerFlags.STOP_ON_MAPCHANGE);
    }

    private static void ApplyTeamDamagePolicy()
    {
        // The engine groups team-damage and inactivity auto-kicks in this switch.
        var autoKick = CounterStrikeSharp.API.Modules.Cvars.ConVar<bool>.Find("mp_autokick");
        if (autoKick?.Value == true) autoKick.Value = false;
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

    public void SaveConfig()
    {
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
