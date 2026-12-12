using System.Xml.Linq;
using CaorenCup.Gamemodes.Infection;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class InfectionTerritoryHudTests
{
    [Fact]
    public void Corner_color_is_per_player_and_independent_of_team()
    {
        var surface = new Surface();
        var hud = new InfectionHudSession(surface);
        var guard = new InfectionHudRecipient(1, 17);
        var infected = new InfectionHudRecipient(2, 18);
        var round = new InfectionHudRound(30, 1, 0, 10);
        hud.StartRound(0);
        hud.Pulse(0, round, [
            InfectionHudRelay.Player(guard, InfectionSide.Guard, null, InfectionTerritorySide.T),
            InfectionHudRelay.Player(infected, InfectionSide.Infected, null, InfectionTerritorySide.CT),
        ]);

        Assert.True(surface.Class(guard, InfectionHudSession.Root, InfectionHudSession.GuardClass));
        Assert.True(surface.CornersAreRed(guard));
        Assert.False(surface.CornersAreRed(infected));
        Assert.False(surface.CornersAreHidden(guard));
        Assert.False(surface.CornersAreHidden(infected));

        hud.Pulse(0.01, round, [
            InfectionHudRelay.Player(guard, InfectionSide.Guard, null, InfectionTerritorySide.Neutral),
            InfectionHudRelay.Player(infected, InfectionSide.Infected, null, null),
        ]);

        Assert.False(surface.CornersAreRed(guard));
        Assert.True(surface.Class(guard, InfectionHudSession.TerritoryPanel, InfectionHudSession.TerritoryNeutral));
        Assert.False(surface.CornersAreHidden(guard));
        Assert.True(surface.CornersAreHidden(infected)); // No living pawn with a known zone.
    }

    [Fact]
    public void Preview_shows_only_corners_only_to_its_recipient_and_retires_the_layout()
    {
        var surface = new Surface();
        var hud = new InfectionHudSession(surface);
        var admin = new InfectionHudRecipient(5, 55);
        var observer = new InfectionHudRecipient(6, 56);
        hud.StartRound(0);
        hud.Pulse(0, new InfectionHudRound(), [
            new(admin, InfectionHudRole.Observer, Territory: InfectionTerritorySide.T),
            new(observer, InfectionHudRole.Observer),
        ]);

        Assert.True(surface.Class(admin, InfectionHudSession.Root, InfectionHudSession.Hidden));
        Assert.True(surface.CornersAreRed(admin));
        Assert.False(surface.CornersAreHidden(admin));
        Assert.DoesNotContain(observer, surface.Recipients);

        hud.Pulse(20, null, []);
        Assert.False(surface.IsAlive);
    }

    [Theory]
    [InlineData(InfectionTerritorySide.T, InfectionTerritorySide.CT, 3, 7)]
    [InlineData(InfectionTerritorySide.CT, InfectionTerritorySide.T, 7, 3)]
    public void Capture_changes_the_active_blend_and_cancellation_restores_owner_color(
        InfectionTerritorySide attacker, InfectionTerritorySide owner, int earlyStep, int lateStep)
    {
        var surface = new Surface();
        var hud = new InfectionHudSession(surface);
        var player = new InfectionHudRecipient(1, 22);
        var round = new InfectionHudRound(30, 1, 0, 10);
        const string panel = InfectionHudSession.TerritoryPanel;
        hud.StartRound(0);
        void Show(double now, int blend) => hud.Pulse(now, round, [new(player, InfectionHudRole.Guard,
            Territory: owner, CaptureBlend: blend)]);

        Show(.3, InfectionHudRelay.Blend(attacker, TimeSpan.FromMilliseconds(300)));
        Assert.True(surface.Class(player, panel, InfectionHudSession.CaptureClass(earlyStep)));
        Show(.7, InfectionHudRelay.Blend(attacker, TimeSpan.FromMilliseconds(700)));
        Assert.False(surface.Class(player, panel, InfectionHudSession.CaptureClass(earlyStep)));
        Assert.True(surface.Class(player, panel, InfectionHudSession.CaptureClass(lateStep)));
        Show(.71, 0);
        Assert.False(surface.Class(player, panel, InfectionHudSession.CaptureClass(lateStep)));
        Assert.Equal(owner == InfectionTerritorySide.T, surface.CornersAreRed(player));
    }

    private sealed class Surface : IInfectionHudSurface
    {
        private readonly Dictionary<(InfectionHudRecipient Player, string Panel, string Name), bool> _classes = [];
        public bool IsAlive { get; private set; }
        internal IEnumerable<InfectionHudRecipient> Recipients => _classes.Keys.Select(key => key.Player);
        public void Create() => IsAlive = true;
        public void Remove()
        {
            IsAlive = false;
            _classes.Clear();
        }

        public void SetClass(InfectionHudRecipient player, string panel, string name, bool enabled) =>
            _classes[(player, panel, name)] = enabled;
        public void SetText(InfectionHudRecipient player, string panel, string name, string value) { }
        internal bool Class(InfectionHudRecipient player, string panel, string name) => _classes[(player, panel, name)];
        internal bool CornersAreRed(InfectionHudRecipient player) =>
            Class(player, InfectionHudSession.TerritoryPanel, InfectionHudSession.TerritoryRed);
        internal bool CornersAreHidden(InfectionHudRecipient player) =>
            Class(player, InfectionHudSession.TerritoryPanel, InfectionHudSession.TerritoryHidden);
    }

    [Fact]
    public void Territory_corners_are_a_passive_sibling_of_the_round_status()
    {
        const string asset = "cs/game-plugin/Features/InGameMenu/resources/panorama/layout/custom_game/caoren_infection_hud.vxml";
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, asset)))
            directory = directory.Parent;
        Assert.NotNull(directory);

        var document = XDocument.Load(Path.Combine(directory.FullName, asset));
        var status = Assert.Single(document.Descendants("Panel"), panel => (string?)panel.Attribute("id") == "infection_hud");
        var corners = Assert.Single(status.Parent!.Elements("Panel"), panel => (string?)panel.Attribute("id") == "infection_territory");
        Assert.Equal(new[] { "InfectionCornerTopLeft", "InfectionCornerTopRight",
            "InfectionCornerBottomLeft", "InfectionCornerBottomRight" },
            corners.Elements("Panel").Select(panel => ((string)panel.Attribute("class")!).Split(' ').Last()));
        Assert.All(corners.Elements("Panel"), panel => Assert.Empty(panel.Elements()));
        Assert.All(corners.DescendantsAndSelf(), panel => Assert.Equal("false", (string?)panel.Attribute("hittest")));
    }
}
