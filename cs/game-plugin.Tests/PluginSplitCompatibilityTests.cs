using System.Reflection;
using CaotaiCup.Contracts;
using CaotaiCup.Features;
using CounterStrikeSharp.API.Core.Hosting;
using CounterStrikeSharp.API.Core.Plugin.Host;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using McMaster.NETCore.Plugins;
using Xunit;

namespace CaotaiCup.GamePlugin.Tests;

public sealed class PluginSplitCompatibilityTests
{
    [Fact]
    public void CoreLoadedInSeparateAssemblyContextSharesTheContractType()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "CaotaiCupCore.dll");
        Assert.True(File.Exists(path));
        using var loader = PluginLoader.CreateFromAssemblyFile(
            path,
            [typeof(IPlugin), typeof(ICaotaiCupCoreApi), typeof(CaotaiCupCoreAccess),
                typeof(PluginCapability<>)],
            options => options.PreferSharedTypes = true);
        var assembly = loader.LoadDefaultAssembly();
        var pluginType = assembly.GetType("CaotaiCup.Core.CaotaiCupCorePlugin", throwOnError: true)!;
        Assert.True(typeof(ICaotaiCupCoreApi).IsAssignableFrom(pluginType));

        // BasePlugin 的构造函数需要游戏宿主；这里只检验跨加载上下文的类型身份。
        var core = (ICaotaiCupCoreApi)System.Runtime.CompilerServices.RuntimeHelpers
            .GetUninitializedObject(pluginType);
        try
        {
            CaotaiCupCoreAccess.Publish(core);
            Assert.Same(core, CaotaiCupCoreAccess.TryGet());
        }
        finally
        {
            CaotaiCupCoreAccess.Withdraw(core);
        }
    }

    [Fact]
    public void CapabilityCanBeAbsentPublishedWithdrawnAndReplaced()
    {
        Assert.Null(CaotaiCupCoreAccess.TryGet());

        var first = new FakeCore();
        CaotaiCupCoreAccess.Publish(first);
        Assert.Same(first, CaotaiCupCoreAccess.TryGet());

        CaotaiCupCoreAccess.Withdraw(first);
        Assert.Null(CaotaiCupCoreAccess.TryGet());

        var next = new FakeCore();
        CaotaiCupCoreAccess.Publish(next);
        Assert.Same(next, CaotaiCupCoreAccess.TryGet());
        CaotaiCupCoreAccess.Withdraw(next);
        Assert.Null(CaotaiCupCoreAccess.TryGet());
    }

    [Fact]
    public void CounterStrikeSharpDiscoversOnlyMatchingDllsAndStopsBelowPlugins()
    {
        using var fixture = new PluginTreeFixture();
        fixture.Create("CaotaiCup/CaotaiCupCore/CaotaiCupCore.dll");
        fixture.Create("CaotaiCup/CaotaiCupQOLs/CaotaiCupQOL_PlaySound/CaotaiCupQOL_PlaySound.dll");
        fixture.Create("CaotaiCup/CaotaiCupGamemodes/CaotaiCupGamemode_RUSH/CaotaiCupGamemode_RUSH.dll");
        fixture.Create("CaotaiCup/Loose.dll");
        fixture.Create("Parent/Parent.dll");
        fixture.Create("Parent/Hidden/Hidden.dll");

        var manager = new PluginManager(new FakeHost(fixture.Path), null!, null!, null!, null!);
        var method = typeof(PluginManager).GetMethod(
            "GetPluginsAssemblyPaths", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var discovered = ((string[])method.Invoke(manager, null)!)
            .Select(path => Path.GetRelativePath(fixture.Path, path).Replace('\\', '/'))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.Equal(4, discovered.Count);
        Assert.Contains("CaotaiCup/CaotaiCupCore/CaotaiCupCore.dll", discovered);
        Assert.Contains("CaotaiCup/CaotaiCupQOLs/CaotaiCupQOL_PlaySound/CaotaiCupQOL_PlaySound.dll", discovered);
        Assert.Contains("CaotaiCup/CaotaiCupGamemodes/CaotaiCupGamemode_RUSH/CaotaiCupGamemode_RUSH.dll", discovered);
        Assert.Contains("Parent/Parent.dll", discovered);
        Assert.DoesNotContain("CaotaiCup/Loose.dll", discovered);
        Assert.DoesNotContain("Parent/Hidden/Hidden.dll", discovered);
    }

    private sealed class FakeCore : ICaotaiCupCoreApi
    {
        public int ContractVersion => CaotaiCupCoreAccess.CurrentContractVersion;
        public CaotaiCupConfig Config { get; } = new();
        public ManagedCvarScope ManagedCvars { get; } = new();
        public string LegacyConfigPath => string.Empty;
        public string ModulesDirectory => string.Empty;
        public ICaotaiCupGameModeRuntime GameModes => throw new NotSupportedException();
        public void SaveConfig() { }
    }

    private sealed class FakeHost(string pluginPath) : IScriptHostConfiguration
    {
        public string RootPath => pluginPath;
        public string PluginPath => pluginPath;
        public string SharedPath => pluginPath;
        public string ConfigsPath => pluginPath;
        public string GameDataPath => pluginPath;
        public string LanguagePath => pluginPath;
    }

    private sealed class PluginTreeFixture : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            AppContext.BaseDirectory, "caotaicup-plugin-fixture-" + Guid.NewGuid().ToString("N"));

        public PluginTreeFixture() => Directory.CreateDirectory(Path);

        public void Create(string relative)
        {
            var file = System.IO.Path.Combine(Path, relative.Replace('/', System.IO.Path.DirectorySeparatorChar));
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, []);
        }

        public void Dispose()
        {
            var basePath = System.IO.Path.GetFullPath(AppContext.BaseDirectory);
            var target = System.IO.Path.GetFullPath(Path);
            if (!target.StartsWith(basePath, StringComparison.OrdinalIgnoreCase) ||
                !System.IO.Path.GetFileName(target).StartsWith("caotaicup-plugin-fixture-", StringComparison.Ordinal))
                throw new InvalidOperationException("Unsafe plugin fixture cleanup path.");
            Directory.Delete(target, recursive: true);
        }
    }
}
