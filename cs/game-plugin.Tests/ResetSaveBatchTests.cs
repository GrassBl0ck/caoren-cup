using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using CaorenCup.Contracts;
using CaorenCup.Core;
using CaorenCup.Features;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

[Collection("Game mode state")]
public sealed class ResetSaveBatchTests
{
    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("cup-reset-tests-");
        public CaorenCupCorePlugin Core { get; }
        public bool Written => Directory.Exists(Core.ModulesDirectory);

        public Fixture()
        {
            // No server or native API is needed: use the production configuration store.
            var store = new CaorenCupConfigStore(_directory.FullName);
            Core = (CaorenCupCorePlugin)RuntimeHelpers.GetUninitializedObject(typeof(CaorenCupCorePlugin));
            typeof(CaorenCupCorePlugin).GetField("_configStore", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(Core, store);
        }

        public CaorenCupConfig Read()
        {
            Assert.True(Written);
            var store = new CaorenCupConfigStore(_directory.FullName);
            store.Load();
            return store.Config;
        }

        public string[] Hashes() => Directory.EnumerateFiles(Core.ModulesDirectory, "*.json")
            .OrderBy(Path.GetFileName)
            .Select(path => Path.GetFileName(path) + ":" + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))))
            .ToArray();

        public void Dispose()
        {
            if (Written)
            {
                foreach (string path in Directory.EnumerateFiles(Core.ModulesDirectory, "*.json")) File.Delete(path);
                Directory.Delete(Core.ModulesDirectory);
            }
            _directory.Delete();
        }
    }

    [Fact]
    public void Twelve_requests_produce_one_final_set_identical_to_direct_saves()
    {
        using var direct = new Fixture();
        using var batched = new Fixture();
        void Update(int i)
        {
            foreach (var instance in new[] { direct.Core, batched.Core })
            {
                instance.Config.HpCap.Min = i;
                instance.Config.PlaySound.Enabled = i < 11;
                instance.Config.HpCap.Enabled = i < 12;
                instance.SaveConfig();
            }
            Assert.False(batched.Written);
            Assert.Equal(i, direct.Read().HpCap.Min);
        }

        batched.Core.BatchResetSaves(() =>
        {
            Update(1);
            batched.Core.BatchResetSaves(() =>
            {
                for (int i = 2; i <= 11; i++) Update(i);
            });
            Update(12);
        });

        Assert.Equal(25, direct.Hashes().Length);
        Assert.Equal(direct.Hashes(), batched.Hashes());
        Assert.Equal(12, batched.Read().HpCap.Min);
    }

    [Fact]
    public void Earlier_request_survives_an_unexpected_abort_and_next_save_is_immediate()
    {
        using var f = new Fixture();
        Assert.Throws<InvalidOperationException>(() => f.Core.BatchResetSaves(() =>
        {
            f.Core.BatchResetSaves(() =>
            {
                f.Core.Config.HpCap.Min = 42;
                f.Core.SaveConfig();
                throw new InvalidOperationException();
            });
        }));
        Assert.Equal(42, f.Read().HpCap.Min);
        f.Core.Config.HpCap.Min = 43;
        f.Core.SaveConfig();
        Assert.Equal(43, f.Read().HpCap.Min);
    }

    [Fact]
    public void Exiting_without_a_save_request_does_not_persist_anything()
    {
        using var f = new Fixture();
        Assert.Throws<InvalidOperationException>(() => f.Core.BatchResetSaves(() => throw new InvalidOperationException()));
        f.Core.BatchResetSaves(() => f.Core.Config.HpCap.Min = 10);
        Assert.False(f.Written);
    }

    [Fact]
    public void A_nested_instance_cannot_steal_or_flush_the_outer_request()
    {
        using var a = new Fixture();
        using var b = new Fixture();
        a.Core.BatchResetSaves(() =>
        {
            b.Core.BatchResetSaves(() =>
            {
                b.Core.Config.HpCap.Min = 20;
                b.Core.SaveConfig();
                a.Core.Config.HpCap.Min = 30;
                a.Core.SaveConfig();
                Assert.False(a.Written || b.Written);
            });
            Assert.Equal(20, b.Read().HpCap.Min);
            Assert.False(a.Written);
        });
        Assert.Equal(30, a.Read().HpCap.Min);
    }

    [Fact]
    public void A_save_from_another_thread_does_not_join_the_reset()
    {
        using var f = new Fixture();
        f.Core.BatchResetSaves(() =>
        {
            f.Core.Config.HpCap.Min = 10;
            f.Core.SaveConfig();
            var worker = new Thread(f.Core.SaveConfig);
            worker.Start();
            Assert.True(worker.Join(TimeSpan.FromSeconds(10)));
            Assert.Equal(10, f.Read().HpCap.Min);
            f.Core.Config.HpCap.Min = 11;
            f.Core.SaveConfig();
            Assert.Equal(10, f.Read().HpCap.Min);
        });
        Assert.Equal(11, f.Read().HpCap.Min);
    }

    [Fact]
    public void Disk_failure_does_not_leave_future_saves_deferred()
    {
        using var f = new Fixture();
        File.WriteAllText(f.Core.ModulesDirectory, "test fixture: directory blocked");
        try { f.Core.BatchResetSaves(f.Core.SaveConfig); }
        finally { File.Delete(f.Core.ModulesDirectory); }
        f.Core.Config.HpCap.Min = 99;
        f.Core.SaveConfig();
        Assert.Equal(99, f.Read().HpCap.Min);
    }

    [Fact]
    public void Real_warmup_reset_saves_successful_changes_before_reporting_partial_failure()
    {
        using var f = new Fixture();
        var managed = new ManagedCvarScope();
        using var modes = new GameModeRuntime(managed, (_, _) => { }, _ => { }, () => "de_dust2", _ => { });
        var type = typeof(CaorenCupCorePlugin);
        type.GetProperty(nameof(f.Core.ManagedCvars))!.SetValue(f.Core, managed);
        type.GetProperty(nameof(f.Core.GameModes))!.SetValue(f.Core, modes);
        var reset = type.GetMethod("ResetFeaturesForWarmup", BindingFlags.Instance | BindingFlags.NonPublic)!
            .CreateDelegate<Action>(f.Core);

        bool wroteEarly = false;
        f.Core.Config.HpCap.Enabled = true;
        CaorenCupModuleDescriptor Module(string name, Action action) =>
            new(f, name, name, name, () => "", () => "", () => "", () => null, action);
        Assert.Empty(CaorenCupModuleRegistry.Snapshot());
        try
        {
            CaorenCupModuleRegistry.Register(Module("first", () =>
            {
                f.Core.Config.HpCap.Min = 15;
                f.Core.SaveConfig();
                wroteEarly |= f.Written;
                throw new InvalidOperationException("controlled failure");
            }));
            CaorenCupModuleRegistry.Register(Module("second", () =>
            {
                f.Core.Config.PlaySound.Enabled = false;
                f.Core.SaveConfig();
                wroteEarly |= f.Written;
            }));
            var ex = Assert.Throws<InvalidOperationException>(reset);
            Assert.Contains("first", ex.Message);
            Assert.False(wroteEarly);
            var persisted = f.Read();
            Assert.False(persisted.HpCap.Enabled);
            Assert.False(persisted.PlaySound.Enabled);
            Assert.Equal(15, persisted.HpCap.Min);
        }
        finally { CaorenCupModuleRegistry.Unregister(f); }
    }
}
