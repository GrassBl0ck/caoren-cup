using CaorenCup.Core;
using CaorenCup.Features.InGameMenu;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class RetiredModulesTests
{
    [Fact]
    public void ConfigStoreDoesNotGenerateRetiredModulesOrOverwriteExistingFiles()
    {
        string directory = Path.Combine(AppContext.BaseDirectory, $"retired-config-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var store = new CaorenCupConfigStore(directory);
            string[] retired = ["EcoGuess", "TaggingControl", "Magic", "FOV", "Alias"];
            store.Load();
            store.Save();
            foreach (string name in retired)
                Assert.False(File.Exists(Path.Combine(store.ModulesDirectory, name + ".json")), name);
            Assert.True(File.Exists(Path.Combine(store.ModulesDirectory, "SkillPoints.json")));

            const string oldModule = "{\"Enabled\":true}";
            foreach (string name in retired)
                File.WriteAllText(Path.Combine(store.ModulesDirectory, name + ".json"), oldModule);
            string legacySeed = "{" + string.Join(",", retired.Select(name => $"\"{name}\":{oldModule}")) + "}";
            File.WriteAllText(store.LegacyConfigPath, legacySeed);
            File.WriteAllText(Path.Combine(store.ModulesDirectory, "SkillPoints.json"), oldModule);

            store.Load();
            Assert.True(store.Config.SkillPoints.Enabled);
            store.Save();

            foreach (string name in retired)
                Assert.Equal(oldModule, File.ReadAllText(Path.Combine(store.ModulesDirectory, name + ".json")));
            Assert.Equal(legacySeed, File.ReadAllText(store.LegacyConfigPath));
        }
        finally
        {
            foreach (string file in Directory.EnumerateFiles(directory, "*.json")) File.Delete(file);
            string modules = Path.Combine(directory, "module-configs");
            if (Directory.Exists(modules))
            {
                foreach (string file in Directory.EnumerateFiles(modules, "*.json")) File.Delete(file);
                Directory.Delete(modules);
            }
            Directory.Delete(directory);
        }
    }

    [Fact]
    public void HelpCatalogsHideRetiredCommandsAndKeepCurrentCommands()
    {
        string[] retired = ["css_eco", "css_tag", "css_magic", "css_fov", "css_alias_reload",
            "css_alias_list", "css_p1", "css_un", "css_radarcolor"];
        var admin = CommandHelpCatalog.Load().Entries.Select(entry => entry.Console).ToArray();
        var player = CommandHelpCatalog.LoadPlayer().Entries.Select(entry => entry.Console).ToArray();
        foreach (string command in retired)
        {
            Assert.DoesNotContain(command, admin);
            Assert.DoesNotContain(command, player);
        }
        Assert.Contains("css_bq", admin);
        Assert.Contains("css_sp", admin);
        Assert.Contains("css_unpause", player);
    }
}
