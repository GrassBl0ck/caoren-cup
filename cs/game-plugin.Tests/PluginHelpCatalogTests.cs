using System.Text;
using CaotaiCup.Contracts;
using CaotaiCup.Core;
using CaotaiCup.Gamemodes.Chaos;
using CaotaiCup.QOL.SimpleHP;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Utils;
using Xunit;

namespace CaotaiCup.GamePlugin.Tests;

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
        foreach (var line in lines) CaotaiCupChat.SendHelp(line, chat.Add);
        Assert.Equal(lines.Length, chat.Count);
        Assert.All(chat, line =>
        {
            Assert.InRange(Encoding.UTF8.GetByteCount(line), 1, CaotaiCupChat.MaxChatBytes);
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
        Assert.Contains(lines, line => line.StartsWith("/chaos interval", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.StartsWith("/chaosnext", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, line => line.Contains("exclusive") || line.Contains("总点数"));
        Assert.Contains(lines, line => line.Contains("/gm start"));
        Assert.Contains(lines, line => line.Contains("/chaos start"));
        Assert.Contains("if (args[0].Equals(\"start\", StringComparison.OrdinalIgnoreCase))", ReadCoreCommands());
    }

    [Fact]
    public void Chaos_only_accepts_the_supported_rotation_interval()
    {
        Assert.True(ChaosPlugin.ParseOptions(["interval", "5"], out var options).Success);
        Assert.Equal("5", options["css_chaos_interval"]);
        Assert.False(ChaosPlugin.ParseOptions(["7", "2-5"], out _).Success);
        Assert.False(ChaosPlugin.ParseOptions(["interval", "6"], out _).Success);
        Assert.False(ChaosPlugin.ParseOptions(["interval", "0"], out _).Success);
    }

    [Theory]
    [InlineData(".hp", true)]
    [InlineData("  .HP ", true)]
    [InlineData("/hp", false)]
    [InlineData(".hp 100", false)]
    [InlineData("输入 .hp", false)]
    [InlineData(null, false)]
    public void Damage_query_shortcut_only_matches_the_whole_chat_message(string? message, bool expected)
    {
        Assert.Equal(expected, CaotaiCupSimpleHpPlugin.IsQueryShortcut(message));
    }

    [Fact]
    public void Dot_hp_suppresses_only_one_matching_chat_dispatch_for_the_same_seat_and_tick()
    {
        var guard = new HpShortcutGuard();
        guard.ObserveChat(1, 42, " .HP ");
        Assert.False(guard.Consume(2, 42, CommandCallingContext.Chat, 1));
        Assert.False(guard.Consume(1, 42, CommandCallingContext.Console, 1));
        Assert.False(guard.Consume(1, 42, CommandCallingContext.Chat, 3));
        Assert.True(guard.Consume(1, 42, CommandCallingContext.Chat, 1));
        Assert.False(guard.Consume(1, 42, CommandCallingContext.Chat, 1));

        guard.ObserveChat(1, 42, ".hp");
        Assert.False(guard.Consume(1, 43, CommandCallingContext.Chat, 1));
    }

    [Theory]
    [InlineData("/hp")]
    [InlineData("!hp")]
    [InlineData(".hp #2 63")]
    [InlineData("/hp #2 63")]
    public void Another_message_in_the_same_tick_does_not_inherit_the_dot_hp_shortcut(string text)
    {
        var guard = new HpShortcutGuard();
        guard.ObserveChat(1, 42, ".hp");
        guard.ObserveChat(1, 42, text);
        Assert.False(guard.Consume(1, 42, CommandCallingContext.Chat, 1));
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
        Assert.Contains("/cchp（.hp）", help);
        Assert.Contains("/ccmenu（/cm）", help);
        Assert.Contains("/ccvote（/cv）", help);
        Assert.Contains("/ccmenu_admin（/ca）", help);
        foreach (var name in new[] { "gm", "gamemode" })
            Assert.Matches($"""AddCommand\("{name}", [^\r\n]+, OnGameModeCommand\);""", source);
        var cvarStart = source.IndexOf("private void OnGameModeCvarCommand(", StringComparison.Ordinal);
        var modes = source[source.IndexOf("private void OnGameModeCommand(", StringComparison.Ordinal)..cvarStart];
        var rootGate = modes.IndexOf("if (!publicHelp && !HasRoot(player))", StringComparison.Ordinal);
        Assert.True(rootGate >= 0, "All mode mutations must run behind the root permission check.");

        var publicQueries = modes[..rootGate];
        Assert.Matches(
            @"if \(info.ArgCount < 2\)\s*\{\s*CaotaiCupCommandHelp\.ReplyLine\(player, ReadMatchStatus\(\)\);\s*foreach \(var line in PluginHelpCatalog\.RenderGameModes\([^\r\n]+\)\)\s*CaotaiCupCommandHelp\.ReplyLine\(player, line\);\s*return;\s*\}",
            publicQueries);
        Assert.Contains("Enumerable.Range(2, info.ArgCount - 2).Select(info.GetArg).ToArray()", publicQueries);
        Assert.Contains("CaotaiCupGameModeRegistry.Find(action) as ICaotaiCupLocalGameModeProvider", publicQueries);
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
            Assert.Contains("CaotaiCupModuleRegistry.Find(info.GetArg(1))", query);
            Assert.DoesNotContain("HasRoot", query);
        }
        Assert.Contains("if (!HasRoot(player))", Handler(source, "InfoCast", "Rules"));
    }

    private static CaotaiCupModuleDescriptor Module(object owner, string key, string name, string type) =>
        new(owner, key, name, type, () => "/internal <管理员参数>", () => "已禁用", () => "说明", () => null, null);

    private static string Handler(string source, string name, string next) => source[
        source.IndexOf($"private void OnCommand{name}(", StringComparison.Ordinal)..
        source.IndexOf($"private void OnCommand{next}(", StringComparison.Ordinal)];

    private static string ReadCoreCommands()
    {
        const string path = "cs/game-plugin/PluginSplit/CaotaiCupCore/CaotaiCupCoreCommands.cs";
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, path);
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
        }
        throw new FileNotFoundException(path);
    }
}
