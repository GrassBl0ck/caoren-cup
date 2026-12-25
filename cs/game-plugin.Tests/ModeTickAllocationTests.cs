using CaorenCup.Gamemodes.Infection;
using CaorenCup.Gamemodes.Random;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class ModeTickAllocationTests
{
    [Fact]
    public void Actor_id_reuse_checks_full_identifier_and_actor_kind()
    {
        const ulong human = 76561198000000001;
        var original = CaorenCupRandomPlugin.ActorId(human, false);
        Assert.Equal(human.ToString(), original);
        Assert.Same(original, CaorenCupRandomPlugin.ActorId(human, false));
        Assert.Equal((human + 256).ToString(), CaorenCupRandomPlugin.ActorId(human + 256, false));
        Assert.Equal(original, CaorenCupRandomPlugin.ActorId(human, false));
        Assert.Equal("bot:257", CaorenCupRandomPlugin.ActorId(257, true));
        Assert.Equal("257", CaorenCupRandomPlugin.ActorId(257, false));
        Assert.Equal("bot:65793", CaorenCupRandomPlugin.ActorId(65793, true));
    }

    [Fact]
    public void Scan_warning_uses_the_first_matching_enemy_in_the_next_second_without_allocating()
    {
        List<CaorenCupRandomPlugin.Scan> scans =
        [
            new(2, 1, 10.5f, 1),
            new(3, 1, 10, 1),
            new(3, 1, 11.01f, 1),
            new(3, 1, 11, 1),
            new(3, 1, 10.75f, 1)
        ];
        Assert.Equal(0f, CaorenCupRandomPlugin.ScanWarningUntil([], 2, 10));
        Assert.Equal(11f, CaorenCupRandomPlugin.ScanWarningUntil(scans, 2, 10));
        Assert.Equal(10.5f, CaorenCupRandomPlugin.ScanWarningUntil(scans, 3, 10));
        Assert.Equal(0f, CaorenCupRandomPlugin.ScanWarningUntil(scans, 2, 12));

        long before = GC.GetAllocatedBytesForCurrentThread();
        float total = 0;
        for (int i = 0; i < 1000; i++)
            total += CaorenCupRandomPlugin.ScanWarningUntil(scans, 2, 10);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(11000f, total);
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void Stable_hud_reuses_rendered_text_but_still_updates_changed_values()
    {
        var surface = new CountingSurface();
        var hud = new InfectionHudSession(surface);
        var round = new InfectionHudRound(42, 5, 3, new InfectionHudEvent("A", 4));
        var players = Enumerable.Range(1, 10).Select(slot =>
            new InfectionHudPlayer(new(slot, (uint)slot), InfectionHudRole.Guard, 2)).ToList();
        hud.StartRound(0);
        hud.Pulse(0, round, players);
        hud.Pulse(1, round, players);
        int initial = surface.Writes;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int n = 2; n < 202; n++) hud.Pulse(n, round, players);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, allocated);
        Assert.Equal(initial, surface.Writes);
        hud.Pulse(202, round with { Event = new InfectionHudEvent("B", 4) }, players);
        Assert.Equal(initial + players.Count, surface.Writes);
        players[0] = players[0] with { SpawnProtectionSeconds = 0 };
        hud.Pulse(202.01, round with { Event = new InfectionHudEvent("B", 4) }, players);
        Assert.Equal(initial + players.Count + 1, surface.Writes);
    }

    private sealed class CountingSurface : IInfectionHudSurface
    {
        public int Writes { get; private set; }
        public bool IsAlive { get; private set; }
        public void Create() => IsAlive = true;
        public void Remove() => IsAlive = false;
        public void SetClass(InfectionHudRecipient player, string panel, string name, bool enabled) { }
        public void SetText(InfectionHudRecipient player, string panel, string name, string value) => Writes++;
    }
}
