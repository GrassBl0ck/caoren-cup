using CaorenCup.Contracts;
using CaorenCup.Features;
using CounterStrikeSharp.API.Core;

namespace CaorenCup;

/// <summary>草台杯特色玩法与通用规则的单个插件宿主。</summary>
public sealed partial class CaorenCupPlugin : BasePlugin, IServiceProvider
{
    public override string ModuleName => "Caotai Cup Fun Commands";
    public override string ModuleVersion => "2.10.0";
    public override string ModuleAuthor => "Graslock + AI";

    private ICaorenCupCoreApi Core => CaorenCupCoreAccess.TryGet()
        ?? throw new InvalidOperationException("Caotai Cup Core is unavailable.");
    private readonly List<ICaorenFeature> _features = new();

    internal ClassicScopedPresets ClassicPresets { get; } = new();

    // Random publishes its provider at load, but emits no effects outside a match.
    // Other providers may supply effects at any time.
    internal static bool MayHavePersonalEffects =>
        CaorenCupPlayerEffectsAccess.TryGet() is not (null or ICaorenCupRandomApi { IsRunning: false });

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
        new WarmupPlan([], typeof(PersonalTaggingEffects)).PrepareImmediately();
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
        PrepareEffectCallbacks();
        Console.WriteLine($"[草台杯] FunCommands loaded. Config seed: {LegacyConfigPath}");
    }

    private readonly CancellationTokenSource _stopPreparing = new();

    // Only compile managed callbacks, never invoke them from the worker.
    private void PrepareEffectCallbacks()
    {
        var token = _stopPreparing.Token;
        var types = _features.Select(f => f.GetType()).Append(typeof(ClassicScopedPresets))
            .Append(typeof(CaorenCupPlugin)).ToArray();
        _ = Task.Run(() =>
        {
            const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Public |
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly |
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Instance;
            foreach (var type in types)
            {
                foreach (var method in type.GetMethods(flags))
                {
                    if (token.IsCancellationRequested) return;
                    if (method.IsAbstract || method.ContainsGenericParameters) continue;
                    try { System.Runtime.CompilerServices.RuntimeHelpers.PrepareMethod(method.MethodHandle); }
                    catch (Exception error) { Console.Error.WriteLine($"[草台杯] {type.Name} 预热跳过：{error.Message}"); }
                }
            }
        }, token);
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
                () =>
                {
                    // Core's authorized global reset must also clear the underlying
                    // admin settings, not only the temporary object bound this round.
                    if (_temporary.Count != 0) ReleaseTemporaryEffects();
                    feature.SetEnabled(false);
                }));
        }
    }

    public override void Unload(bool hotReload)
    {
        _stopPreparing.Cancel();
        ReleaseTemporaryEffects();
        ClassicPresets.Clear();
        CaorenCupPlayerEffectsAccess.UnregisterConsumer(this);
        CaorenCupModuleRegistry.Unregister(this);
        foreach (var feature in _features)
            feature.OnUnload();
        _features.Clear();
    }
}
