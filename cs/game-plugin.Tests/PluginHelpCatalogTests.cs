using System.Text;
using CaorenCup.Contracts;
using CaorenCup.Core;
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
    public void Gm_only_names_available_mode_commands_and_keeps_real_minigame_commands()
    {
        var owner = new object();
        var modules = new[] { Module(owner, "BombQuizFeature", "黑客攻防", "BombQuizFeature"),
            Module(owner, "EcoGuessFeature", "经济谛听", "EcoGuessFeature") };
        var duel = new GameModeDescriptor("duel", "单挑", "duel", [], null, 0, []);
        var competitive = new GameModeDescriptor("competitive", "竞技", "competitive", [], null, 0, []);
        var lines = PluginHelpCatalog.RenderGameModes([competitive, duel with { Available = false }], modules).ToArray();
        Assert.Contains(lines, line => line.Contains("/gm competitive"));
        Assert.DoesNotContain(lines, line => line.Contains("/gm duel"));
        Assert.DoesNotContain(PluginHelpCatalog.RenderGameModes([], []), line => line.Contains("/gm duel"));
        var duelLines = PluginHelpCatalog.RenderGameModes([duel], modules).ToArray();
        Assert.Contains(duelLines, line => line.StartsWith("/gm duel：选择单挑（管理员）", StringComparison.Ordinal));
        Assert.Contains(duelLines, line => line.Contains("/gm start"));
        Assert.Contains(duelLines, line => line.Contains("/gm stop"));
        Assert.Contains(duelLines, line => line.StartsWith("/gm duel help：所有玩家", StringComparison.Ordinal) &&
            line.Contains("其他单挑子命令仅限管理员"));
        Assert.All(duelLines, line =>
            Assert.DoesNotMatch(@"(?i)/(?:duel(?:_maps?)?|dp|dr)\b|/gm duel (?:start|stop)\b", line));
        Assert.Contains(lines, line => line.Contains("/bq <题型组合>"));
        Assert.DoesNotContain(lines, line => line.Contains("/eco"));
        Assert.DoesNotContain(PluginHelpCatalog.RenderGameModes([competitive], [modules[1]]),
            line => line.Contains("=== 小玩法") || line.Contains("/eco"));
        Assert.DoesNotContain(lines, line => line.Contains("/gm bomb") || line.Contains("/gm eco"));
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
        Assert.Contains("/crhp（或 .hp）", help);
        Assert.Contains("/cm（/crcmenu）", help);
        foreach (var name in new[] { "gm", "gamemode" })
            Assert.Matches($"""AddCommand\("{name}", [^\r\n]+, OnGameModeCommand\);""", source);
        var cvarStart = source.IndexOf("private void OnGameModeCvarCommand(", StringComparison.Ordinal);
        var modes = source[source.IndexOf("private void OnGameModeCommand(", StringComparison.Ordinal)..cvarStart];
        var rootGate = modes.IndexOf("if (!publicHelp && !HasRoot(player))", StringComparison.Ordinal);
        Assert.True(rootGate >= 0, "All mode mutations must run behind the root permission check.");

        var publicQueries = modes[..rootGate];
        Assert.Matches(
            @"if \(info.ArgCount < 2\)\s*\{\s*foreach \(var line in PluginHelpCatalog\.RenderGameModes\([^\r\n]+\)\)\s*CaorenCupCommandHelp\.ReplyLine\(player, line\);\s*return;\s*\}",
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
