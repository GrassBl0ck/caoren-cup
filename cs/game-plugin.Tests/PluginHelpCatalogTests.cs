using System.Text;
using CaorenCup.Contracts;
using CaorenCup.Core;
using CaorenCup.Gamemodes.Chaos;
using CounterStrikeSharp.API.Modules.Utils;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class PluginHelpCatalogTests
{
    [Fact]
    public void Mods_lists_real_short_commands_for_loaded_rules_only()
    {
        var owner = new object();
        string[] keys = ["DoubleJumpFeature", "KillHealFeature", "LhImmFeature", "ModifierFeature",
            "BombQuizFeature", "EcoGuessFeature", "TaggingControlFeature", "MagicFeature", "FOVFeature",
            "AliasFeature", "RadarColorFeature", "SkillPointsFeature", "FutureGadgetFeature"];
        var modules = keys.Select(key => Module(owner, key, key, key)).ToArray();
        var lines = PluginHelpCatalog.Render(modules).ToArray();
        Assert.Equal(new[] { "/kh", "/lhimm", "/dj", "/combat", "/hpcap" }, lines
            .Where(line => line.Contains('｜')).Select(line => line.Split('｜')[2].Split(' ')[0]));
        Assert.DoesNotContain(lines, line => line.Contains("/info"));
        Assert.Single(PluginHelpCatalog.Render([]), line => line.Contains('｜'));

        var chat = new List<string>();
        foreach (var line in lines) CaorenCupChat.SendHelp(line, chat.Add);
        Assert.Equal(lines.Length, chat.Count);
        Assert.All(chat, line =>
        {
            Assert.InRange(Encoding.UTF8.GetByteCount(line), 1, CaorenCupChat.MaxChatBytes);
            Assert.StartsWith($" {ChatColors.Green}[草台杯]{ChatColors.Default} ", line);
            Assert.Equal(1, line.Split("[草台杯]").Length - 1);
        });
    }

    [Fact]
    public void Gm_only_lists_its_own_available_commands()
    {
        var duel = new GameModeDescriptor("duel", "单挑", "duel", [], null, 0, []);
        var competitive = new GameModeDescriptor("competitive", "竞技", "competitive", [], null, 0, []);
        var lines = PluginHelpCatalog.RenderGameModes([competitive, duel with { Available = false }]).ToArray();
        Assert.Contains(lines, line => line.Contains("/gm competitive（/gm comp）"));
        Assert.DoesNotContain(lines, line => line.Contains("/gm duel"));
        Assert.DoesNotContain(PluginHelpCatalog.RenderGameModes([]), line => line.Contains("/gm duel"));
        var duelLines = PluginHelpCatalog.RenderGameModes([duel]).ToArray();
        Assert.Contains(duelLines, line => line.StartsWith("/gm duel：选择单挑", StringComparison.Ordinal));
        Assert.Contains(duelLines, line => line.Contains("/gm start"));
        Assert.Contains(duelLines, line => line.Contains("/gm stop"));
        Assert.All(duelLines, line =>
            Assert.DoesNotMatch(@"(?i)/(?:duel(?:_maps?)?|dp|dr)\b|/gm duel (?:start|stop)\b", line));
        Assert.All(lines.Concat(duelLines), line =>
        {
            Assert.StartsWith("/gm", line);
            Assert.DoesNotMatch(@"/(?!gm(?:\b|：))[a-z]", line);
        });
    }

    [Theory]
    [InlineData("comp", "competitive")]
    [InlineData("unb", "unbalanced")]
    [InlineData(" DM ", "deathmatch")]
    [InlineData("under", "under")]
    [InlineData("rush", "rush")]
    public void Mode_selection_only_resolves_the_requested_aliases(string name, string expected) =>
        Assert.Equal(expected, PluginHelpCatalog.ResolveMode(name));

    [Fact]
    public void Standalone_chaos_help_lists_combined_parameters_separately()
    {
        var mode = new GameModeDescriptor("chaos", "规则轮盘", "chaos", [], null, 20, []);
        var lines = PluginHelpCatalog.RenderModeCommands(mode).ToArray();
        Assert.Contains("/chaos <影响力总点数> <最低BUFF数>-<最高BUFF数>", lines);
        Assert.Contains(lines, line => line.StartsWith("影响力总点数：", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.StartsWith("最低BUFF数-最高BUFF数：", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.StartsWith("/chaos exclusive ", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("/gm start"));
        Assert.Contains(lines, line => line.Contains("/chaos start"));
        Assert.Contains("if (args[0].Equals(\"start\", StringComparison.OrdinalIgnoreCase))", ReadCoreCommands());
    }

    [Fact]
    public void Chaos_options_parse_two_settings_and_reject_invalid_ranges()
    {
        Assert.True(ChaosPlugin.ParseOptions(["7", "2-5"], out var options).Success);
        Assert.Equal("7", options["css_chaos_budget"]);
        Assert.Equal("2-5", options["css_chaos_count"]);
        Assert.False(ChaosPlugin.ParseOptions(["7", "5-2"], out _).Success);
        Assert.False(ChaosPlugin.ParseOptions(["0", "2-5"], out _).Success);
    }

    [Fact]
    public void Entry_points_keep_query_names_and_mode_permission_boundary()
    {
        var source = ReadCoreCommands();
        Assert.DoesNotContain("help_plu", source, StringComparison.OrdinalIgnoreCase);
        foreach (var (name, handler) in new[] { ("mod", "Modifications"), ("css_mod", "Modifications"),
                     ("mods", "Modifications"), ("modifications", "Modifications"),
                     ("css_mods", "Modifications"), ("css_modifications", "Modifications"),
                     ("info", "Info"), ("status", "Status"), ("info_cast", "InfoCast") })
            Assert.Matches($"AddCommand\\(\"{name}\", [^\\r\\n]+, OnCommand{handler}\\);", source);

        var help = Handler(source, "Help", "Modifications");
        Assert.Contains("/crhp", help);
        Assert.Contains("/cm（/crcmenu）", help);
        foreach (var name in new[] { "gm", "gamemode" })
            Assert.Matches($"""AddCommand\("{name}", [^\r\n]+, OnGameModeCommand\);""", source);
        var cvarStart = source.IndexOf("private void OnGameModeCvarCommand(", StringComparison.Ordinal);
        var modes = source[source.IndexOf("private void OnGameModeCommand(", StringComparison.Ordinal)..cvarStart];
        var rootGate = modes.IndexOf("if (!publicHelp && !HasRoot(player))", StringComparison.Ordinal);
        Assert.True(rootGate >= 0, "All mode mutations must run behind the root permission check.");

        var publicQueries = modes[..rootGate];
        Assert.Matches(
            @"if \(info.ArgCount < 2\)\s*\{\s*CaorenCupCommandHelp\.ReplyLine\(player, ReadMatchStatus\(\)\);\s*foreach \(var line in PluginHelpCatalog\.RenderGameModes\([^\r\n]+\)\)\s*CaorenCupCommandHelp\.ReplyLine\(player, line\);\s*return;\s*\}",
            publicQueries);
        Assert.Contains("Enumerable.Range(2, info.ArgCount - 2).Select(info.GetArg).ToArray()", publicQueries);
        Assert.Contains("CaorenCupGameModeRegistry.Find(action) as ICaorenCupLocalGameModeProvider", publicQueries);
        Assert.Matches(
            """var publicHelp = provider\?\.Descriptor\.Available == true && args\.Length == 1 &&\s*string\.Equals\(args\[0\]\.Trim\(\), "help", StringComparison\.OrdinalIgnoreCase\);""",
            publicQueries);
        Assert.DoesNotContain("HandleCommand(", publicQueries);
        Assert.DoesNotContain("ApplyMatchAdminAction(", publicQueries);

        var guardedActions = modes[rootGate..];
        Assert.Matches(
            @"(?s)^if \(!publicHelp && !HasRoot\(player\)\)\s*\{[^}]*return;\s*\}.*?provider\.HandleCommand\(args, GameModes\.State,",
            guardedActions);
        Assert.Contains("ApplyMatchAdminAction(new(MatchAdminAction.Start))", guardedActions);
        Assert.Contains("ApplyMatchAdminAction(new(MatchAdminAction.Stop))", guardedActions);
        Assert.Contains("ApplyMatchAdminAction(new(MatchAdminAction.SelectMode, ModeId: action))", guardedActions);
        var modeCommand = modes[modes.IndexOf("private void OnModeCommand(", StringComparison.Ordinal)..];
        Assert.Matches(
            @"(?s)if \(!HasRoot\(player\)\)\s*\{[^}]*return;\s*\}.*?StartNamedMode\(modeId, args.Length\)",
            modeCommand);
        Assert.Matches(
            @"(?s)if \(!HasRoot\(player\)\)\s*\{[^}]*return;\s*\}.*?GameModes\.SetOverride\(name, value, webSource: false\)",
            source[cvarStart..]);
        foreach (var (handler, next) in new[] { ("Status", "Info"), ("Info", "InfoCast") })
        {
            var query = Handler(source, handler, next);
            Assert.Contains("CaorenCupModuleRegistry.Find(info.GetArg(1))", query);
            Assert.DoesNotContain("HasRoot", query);
        }
        Assert.Contains("if (!HasRoot(player))", Handler(source, "InfoCast", "Rules"));
    }

    private static CaorenCupModuleDescriptor Module(object owner, string key, string name, string type) =>
        new(owner, key, name, type, () => "/internal <管理员参数>", () => "已禁用", () => "说明", () => null, null);

    private static string Handler(string source, string name, string next) => source[
        source.IndexOf($"private void OnCommand{name}(", StringComparison.Ordinal)..
        source.IndexOf($"private void OnCommand{next}(", StringComparison.Ordinal)];

    private static string ReadCoreCommands()
    {
        const string path = "cs/game-plugin/PluginSplit/CaorenCupCore/CaorenCupCoreCommands.cs";
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, path);
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
        }
        throw new FileNotFoundException(path);
    }
}
