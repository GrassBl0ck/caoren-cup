using CaorenCup.Contracts;
using CaorenCup.Features;
using CounterStrikeSharp.API.Core;

namespace CaorenCup;

/// <summary>草人杯特色玩法与通用规则的单个插件宿主。</summary>
public sealed partial class CaorenCupPlugin : BasePlugin, IServiceProvider
{
    public override string ModuleName => "CaorenCup Fun Commands";
    public override string ModuleVersion => "2.2.3";
    public override string ModuleAuthor => "Graslock + AI";

    private ICaorenCupCoreApi Core => CaorenCupCoreAccess.TryGet()
        ?? throw new InvalidOperationException("CaorenCupCore is unavailable.");
    private readonly List<ICaorenFeature> _features = new();

    internal ClassicScopedPresets ClassicPresets { get; } = new();

    public CaorenCupConfig Config => Core.Config;
    public ManagedCvarScope ManagedCvars => Core.ManagedCvars;
    public string LegacyConfigPath => Core.LegacyConfigPath;
    public string ConfigModulesDirectory => Core.ModulesDirectory;

    public void SaveConfig() { if (!_changingTemporaryEffect) Core.SaveConfig(); }
    public void MeasurePerformance(string callbackName, Action callback) => callback();
    public T MeasurePerformance<T>(string callbackName, Func<T> callback) => callback();

    public override void Load(bool hotReload) => ModifierVisualEffects.Precache(this);

    public override void OnAllPluginsLoaded(bool hotReload)
    {
        _ = Core;
        ClassicPresets.Init(this);
        ProtectTemporaryCommands();

        InitFeatures(new ICaorenFeature[]
        {
            new BombQuizFeature(),
            new FireHealFeature(),
            new KillHealFeature(),
            new BleedFeature(),
            new SmokeFeature(),
            new MoneyFeature(),
            new DamageFeature(),
            new FriendlyFireFeature(),
        });

        // Keep the personal effect in its existing order among hurt hooks, without a public module.
        RegisterEventHandler<EventPlayerHurt>(PersonalTaggingEffects.OnPlayerHurt, HookMode.Post);

        InitFeatures(new ICaorenFeature[]
        {
            new DoubleJumpFeature(),
            new EspFeature(),
            new OneHpFeature(),
            new IncDmgFeature(),
            new AmmoFeature(),
            new KbFeature(),
            new BladeAuraFeature(),
            new ArmorFeature(),
            new LhImmFeature(),
            new WeaponSpeedFeature(),
            new AccuracyFeature(),
            new LoadoutFeature(),
            new ModifierFeature(),
            new MovementRulesFeature(),
            new FriendsVineFeature(),
            new HeadSizeFeature(),
            new PresetFeature(),
        });

        CaorenCupPlayerEffectsAccess.RegisterConsumer(this);
        Console.WriteLine($"[草人杯] FunCommands loaded. Config seed: {LegacyConfigPath}");
    }

    private void InitFeatures(ICaorenFeature[] features)
    {
        foreach (var feature in features)
        {
            feature.OnConfigParsed(Config);
            feature.Init(this);
            _features.Add(feature);

            CaorenCupModuleRegistry.Register(new CaorenCupModuleDescriptor(
                this,
                feature.GetType().Name,
                feature.FeatureName,
                feature.GetType().Name,
                feature.GetHelpEntry,
                feature.GetStatusInfo,
                feature.GetFeatureDescription,
                feature.GetPublicConfigInfo,
                () => feature.SetEnabled(false)));
        }
    }

    public override void Unload(bool hotReload)
    {
        ReleaseTemporaryEffects();
        ClassicPresets.Clear();
        CaorenCupPlayerEffectsAccess.UnregisterConsumer(this);
        CaorenCupModuleRegistry.Unregister(this);
        foreach (var feature in _features)
            feature.OnUnload();
        _features.Clear();
    }
}
