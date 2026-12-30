using System.Reflection;
using System.Runtime.CompilerServices;
using CaotaiCup.Contracts;
using CaotaiCup.Features.InGameMenu;
using CounterStrikeSharp.API.Core.Commands;
using Xunit;

namespace CaotaiCup.GamePlugin.Tests;

public sealed class FirstRoundGuideMenuTests
{
    [Fact]
    public void Exiting_all_menus_does_not_reopen_the_shop_after_reviewing_a_guide()
    {
        var review = new CaotaiCupInGameMenuPlugin.GuideWindow("random", null, ReturnToDraft: true);
        Assert.True(review.ShouldReturnToDraft(exitAll: false));
        Assert.False(review.ShouldReturnToDraft(exitAll: true));
        Assert.False((review with { Sequence = 2 }).ShouldReturnToDraft(exitAll: false));
        Assert.False((review with { ReturnToDraft = false }).ShouldReturnToDraft(exitAll: false));
    }

    [Fact]
    public void Guide_titles_match_the_six_modes_and_only_advertise_a_registered_alias()
    {
        foreach (var id in new[] { "unbalanced", "chaos", "undercover", "random", "ability", "infection" })
        {
            Assert.Contains("/help 可重看", CaotaiCupInGameMenuPlugin.GuideTitle(id, true));
            Assert.Contains("/cchelp 可重看", CaotaiCupInGameMenuPlugin.GuideTitle(id, false));
        }
        foreach (var id in new[] { "competitive", "duel", "rush", "deathmatch", "warmup" })
            Assert.Null(CaotaiCupInGameMenuPlugin.GuideTitle(id, true));
    }

    [Theory]
    [InlineData("unbalanced", "按键和指令")]
    [InlineData("infection", "注意事项", "其他帮助")]
    [InlineData("chaos", "你的目标和注意事项", "其他帮助")]
    [InlineData("random", "强化券的获取", "数值和机制规范", "按键和指令")]
    [InlineData("ability", "你的目标和注意事项", "数值规范", "按键和指令")]
    [InlineData("undercover", "你的目标和注意事项", "数值规范")]
    public void Guide_sections_after_the_introduction_match_the_mode(string mode, params string[] headings)
    {
        var lines = CaotaiCupInGameMenuPlugin.FirstRoundGuideCopy[mode].Lines;
        Assert.Equal(headings, lines.Select(line => line.Heading).OfType<string>());
    }

    [Fact]
    public void Check_the_real_css_registry_shape_and_do_not_shadow_a_loaded_command()
    {
        // The normal constructor requires a running engine. Populate just the registry read by the alias guard.
        var registry = (CommandManager)RuntimeHelpers.GetUninitializedObject(typeof(CommandManager));
        var commands = new Dictionary<string, IList<CommandDefinition>>(StringComparer.OrdinalIgnoreCase);
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(CommandManager).GetField("_commandDefinitions", flags)!.SetValue(registry, commands);
        var decorator = (PluginCommandManagerDecorator)RuntimeHelpers.GetUninitializedObject(typeof(PluginCommandManagerDecorator));
        typeof(PluginCommandManagerDecorator).GetField("_inner", flags)!.SetValue(decorator, registry);
        commands.Add("helpall", []);
        Assert.True(CaotaiCupInGameMenuPlugin.CanRegisterHelp(decorator));
        commands.Add("css_HELP", []);
        Assert.False(CaotaiCupInGameMenuPlugin.CanRegisterHelp(decorator));
        commands.Clear();
        commands.Add("help", []);
        Assert.False(CaotaiCupInGameMenuPlugin.CanRegisterHelp(registry));
    }

    [Fact]
    public void Replay_and_stale_clicks_cannot_acknowledge_the_shared_countdown()
    {
        var service = new Guide();
        Assert.True(new CaotaiCupInGameMenuPlugin.GuideWindow("random", null).Confirm(1, service));
        Assert.False(new CaotaiCupInGameMenuPlugin.GuideWindow("random", 1).Confirm(1, service));
        Assert.Empty(service.Acknowledged);
        Assert.True(new CaotaiCupInGameMenuPlugin.GuideWindow("random", 2).Confirm(2, service));
        Assert.Equal([2UL], service.Acknowledged);
    }

    private sealed class Guide : ICaotaiCupFirstRoundGuide
    {
        internal HashSet<ulong> Acknowledged { get; } = [];
        public FirstRoundGuideView? ViewFor(ulong steamId) => new(2, "random");
        public bool HoldsRoundPresentation(string modeId) => true;
        public bool Acknowledge(ulong steamId, long sequence) => Acknowledged.Add(steamId);
    }
}
