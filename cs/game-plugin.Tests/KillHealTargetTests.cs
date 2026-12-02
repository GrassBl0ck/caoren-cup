using CaorenCup.Core;
using CaorenCup.Features;
using CounterStrikeSharp.API.Modules.Utils;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class KillHealTargetTests
{
    [Theory]
    [InlineData("3", 3)]
    [InlineData("\"ViP\"", -1)]
    [InlineData("null", -1)]
    public void Old_config_overrides_all_seed_without_applying_or_rewriting(string rawTarget, int expected)
    {
        var directory = Directory.CreateTempSubdirectory("caoren-kh-");
        try
        {
            var store = new CaorenCupConfigStore(directory.FullName);
            File.WriteAllText(store.LegacyConfigPath, """{"KillHeal":{"Enabled":true,"TargetMode":0}}""");
            Directory.CreateDirectory(store.ModulesDirectory);
            var path = Path.Combine(store.ModulesDirectory, "KillHeal.json");
            var oldConfig = $$"""{"Enabled":true,"TargetMode":{{rawTarget}},"HealAmount":-20,"VipFlag":"@css/vip"}""";
            File.WriteAllText(path, oldConfig);

            for (int pass = 0; pass < 2; pass++)
            {
                store.Load();
                var settings = store.Config.KillHeal;
                Assert.True(settings.Enabled);
                Assert.Equal(expected, settings.TargetMode);
                Assert.Equal(-20, settings.HealAmount);
                Assert.False(KillHealFeature.MatchesTarget(settings.TargetMode, (int)CsTeam.Terrorist));
                Assert.False(KillHealFeature.MatchesTarget(settings.TargetMode, (int)CsTeam.CounterTerrorist));
                var feature = new KillHealFeature();
                feature.OnConfigParsed(store.Config);
                Assert.Null(feature.GetPublicConfigInfo());
                Assert.Contains("未生效", feature.GetStatusInfo());
                Assert.Equal(oldConfig, File.ReadAllText(path));
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("ct", 2, 37)]
    [InlineData("T -", 1, 37)]
    [InlineData("all -25", 0, -25)]
    [InlineData("all 0", 0, 0)]
    [InlineData("all 5 1-100", 0, 5)]
    [InlineData("0", -1, 37)]
    [InlineData("OFF", -1, 37)]
    [InlineData("false", -1, 37)]
    public void Parser_keeps_existing_targets_signed_values_and_preserve_syntax(string input, int mode, int amount)
    {
        Assert.True(KillHealFeature.TryParseSettings(input.Split(' '), 37, out int parsedMode, out int parsedAmount));
        Assert.Equal((mode, amount), (parsedMode, parsedAmount));
    }

    [Theory]
    [InlineData("")]
    [InlineData("vip 20")]
    [InlineData("all twenty")]
    [InlineData("all 20 junk")]
    [InlineData("0 junk")]
    [InlineData("ct 1 2 3")]
    public void Parser_rejects_bare_input_and_illegal_parameters(string input) =>
        Assert.False(KillHealFeature.TryParseSettings(input.Split(' ', StringSplitOptions.RemoveEmptyEntries), 37, out _, out _));

    [Theory]
    [InlineData(0, true, true)]
    [InlineData(1, true, false)]
    [InlineData(2, false, true)]
    public void Supported_targets_keep_existing_team_rules(int mode, bool t, bool ct)
    {
        Assert.Equal(t, KillHealFeature.MatchesTarget(mode, (int)CsTeam.Terrorist));
        Assert.Equal(ct, KillHealFeature.MatchesTarget(mode, (int)CsTeam.CounterTerrorist));
    }
}
