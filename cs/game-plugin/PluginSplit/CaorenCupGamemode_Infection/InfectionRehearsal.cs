namespace CaorenCup.Gamemodes.Infection;

internal static class InfectionRehearsal
{
    internal static void Round()
    {
        var round = new InfectionRound([1, 2], [3, 4, 5, 6, 7, 8, 9, 10], 0);
        round.Advance(1, 1);
        round.Death(3, 1, InfectionCombat.Classify("weapon_ak47"));
        round.Death(2, 4, InfectionKillCause.Combat);
        round.Advance(2, 2);
        round.Respawned(3);
        round.Disconnect(4);
    }

    internal static void Hud()
    {
        var session = new InfectionHudSession(new PreviewSurface());
        var seats = Enumerable.Range(1, 10).Select(i => new InfectionHudPlayer(new(i, (uint)i),
            i <= 2 ? InfectionHudRole.Guard : InfectionHudRole.Infected, 2)).ToArray();
        session.StartRound(0);
        session.Pulse(1, new(299, 2, 0, new("warmup", 10)), seats);
        seats[0] = seats[0] with { Role = InfectionHudRole.Infected, SpawnProtectionSeconds = null };
        session.Pulse(2, new(298, 1, 1), seats);
        session.Stop(3);
    }

    private sealed class PreviewSurface : IInfectionHudSurface
    {
        public bool IsAlive { get; private set; }
        public void Create() => IsAlive = true;
        public void Remove() => IsAlive = false;
        public void SetClass(InfectionHudRecipient player, string panel, string name, bool enabled) { }
        public void SetText(InfectionHudRecipient player, string panel, string name, string value) { }
    }
}
