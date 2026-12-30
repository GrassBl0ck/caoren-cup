using Caoren;
using Caoren.AbilityMode;
using CaotaiCup;
using CaotaiCup.Contracts;
using CaotaiCup.Gamemodes.Ability;
using CaotaiCup.Gamemodes.Infection;
using Xunit;

namespace CaotaiCup.GamePlugin.Tests;

public sealed class AbilityReplayTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Warmup_countdown_is_owned_by_core_not_editable_by_the_host(bool webSource)
    {
        var mode = new AbilityGameModeProvider(null!).Descriptor;
        var timer = mode.Cvars.Single(c => c.Name == "mp_warmup_pausetimer");
        Assert.Equal("1", timer.DefaultValue);
        var change = new Dictionary<string, string> { [timer.Name] = "0" };
        Assert.False(GameModeCvarValidator.Validate(mode, change, webSource).Success);
    }

    [Fact]
    public void MixedRoster_RepeatedRounds()
    {
        var now = DateTimeOffset.UnixEpoch.AddDays(1);
        var catalog = AbilityDefinitionCatalog.CreateProduction();
        var seats = AbilityCatalogContract.Roles.Select((role, index) => new AbilitySeatState(
            new AbilitySyncSeat
            {
                PlayerId = role.Id,
                SteamId = (76561198000050000L + index).ToString(),
                RosterTeam = role.Id is "witch" or "assassin" or "balance" or "glass_cannon" ? "B" : "A",
                InitialSide = "CT",
                AbilityId = role.Id
            }, catalog.Get(role.Id))).ToDictionary(s => s.SeatId);
        var roles = new AbilityRoleCoordinator(AbilityRoleRegistry.Create(new AbilityRoleSettings()),
            new MovementModifierService(), () => now);
        roles.BindSeats(seats.Values);
        Assert.Equal(13, roles.Players.Count);
        AbilityRolePlayer Player(string id) => roles.GetPlayer(id)!;
        void Cast(string id) => Assert.True(roles.ActiveHandlers[id].TryCreateEffect(seats[id], 12).Ok, id);
        var tank = Player("tank");
        var glass = Player("glass_cannon");
        var clock = new AbilityRewindClock();
        for (int round = 0; round < 20; round++)
        {
            now = now.AddMinutes(3);
            var timeline = new AbilityRewindRound("audit", 1, 1, round.ToString());
            Assert.True(clock.Observe(timeline, 1, 1f / 64, true).NewTimeline);
            Assert.Equal(15000, clock.Observe(timeline, 961, 1f / 64, true).Milliseconds);
            foreach (var p in roles.Players)
            {
                p.Seat.BeginLife(timeline.RoundKey);
                p.Money = 2000;
                p.BaseHealth = 100;
                roles.OnSpawn(p, 100);
            }
            Assert.Equal(200, tank.BaseHealth);
            Assert.Equal(10, glass.BaseHealth);
            Cast("balance");
            Assert.Equal(40, tank.TemporaryHealth);
            Cast("medic");
            Assert.Equal(200, tank.BaseHealth);
            Cast("tank");
            Assert.Equal(.2, roles.GetIncomingDamageMultiplier(tank.Seat, false, RoleDamageKind.Firearm, 0), 5);
            Cast("capitalist");
            Assert.True(glass.Money < 2000 && tank.Money > 2000);
            Cast("berserker");
            Assert.Equal(1.3, roles.Berserker.GetFireRateMultiplier(seats["berserker"]));
            Cast("assassin");
            Assert.True(roles.Assassin.IsHidden(seats["assassin"], now));
            Cast("commander");
            Assert.Equal(4, roles.Commander.BuildHud(Player("commander"), roles.Players, now).VisibleEnemyCount);
            Cast("utility_specialist");
            Assert.True(roles.UtilitySpecialist.TryBookRefund(seats["utility_specialist"], "same", "weapon_hegrenade", now));
            Cast("sky_courier");
            Assert.True(roles.SkyCourier.IsPrepared(seats["sky_courier"]));
            Assert.Equal(0, roles.GetOutgoingDamageMultiplier(seats["snow_golem"], RoleDamageKind.Firearm));
            Cast("snow_golem");
            Assert.Equal(1, roles.GetOutgoingDamageMultiplier(seats["snow_golem"], RoleDamageKind.Firearm));
            Cast("glass_cannon");
            var hit = Assert.Single(roles.GlassCannon.OnFormalDeath(glass.Seat, default, [tank], _ => true));
            Assert.Equal(48, roles.ApplyGlassCannonHit(hit, tank.BaseHealth));
            roles.OnDeath(glass);
            Assert.True(roles.Witch.ObserveHit(seats["witch"], tank.Seat, 1, null, now));
            Assert.True(roles.Witch.Deepen(seats["witch"], tank.Seat, now));
            Assert.NotEmpty(roles.Witch.TakeDueTicks(tank.Seat, now.AddSeconds(1)));
            var undo = new IstaruRewindTransaction();
            Assert.Throws<InvalidOperationException>(() => undo.Apply("pawn", () =>
            {
                tank.BaseHealth = 200;
                throw new InvalidOperationException();
            }, () => tank.BaseHealth = 48));
            Assert.Empty(undo.Rollback());
            Assert.Equal(48, tank.BaseHealth);
            roles.OnDeath(tank);
            Assert.Empty(roles.Witch.TakeDueTicks(tank.Seat, now.AddSeconds(3)));
            tank.Seat.BeginLife(timeline.RoundKey);
            roles.OnSpawn(tank, 100);
            Assert.Equal(200, tank.BaseHealth);
            Assert.Equal(.9, roles.Movement.GetCombined("tank"));
            roles.OnRoundEnded();
            foreach (var p in roles.Players)
            {
                Assert.Empty(p.Seat.RecoverableUntil);
                Assert.Equal(0, p.TemporaryHealth);
                Assert.Equal(1, roles.Movement.GetCombined(p.Seat.SeatId));
                p.Seat.ResetRoundState();
            }
        }
        roles.ClearAll();
        roles.BindSeats([]);
        Assert.Empty(roles.Players);
    }
}
public sealed class InfectionReplayTests
{
    private sealed class Host : IInfectionRoundHost, IInfectionRespawn, IInfectionLoadout
    {
        internal readonly Dictionary<uint, InfectionPlayer> Roster = [];
        internal readonly List<(uint Id, InfectionSide Side)> Spawns = [];
        internal readonly List<InfectionSpawn> Loadouts = [];
        internal readonly List<InfectionResult> Results = [];
        internal int NativeStarts;
        private uint _pawn = 100;

        internal void Join(uint id, InfectionSide side) => Roster[id] = new(id, side, ++_pawn);
        internal void Kill(uint id) => Roster[id] = Roster[id] with { AlivePawn = null };
        public IReadOnlyList<InfectionPlayer> Players() => Roster.Values.OrderBy(p => p.Id).ToArray();
        public InfectionPlayer? Find(uint id) => Roster.TryGetValue(id, out var p) ? p : null;
        public void SetSide(uint id, InfectionSide side) => Roster[id] = Roster[id] with { Side = side, IsUnassigned = false };
        public void BeginNativeRound() => NativeStarts++;
        public void EndNativeRound(InfectionResult result, int kills) => Results.Add(result);
        public void Announce(string message) { }
        public void Spawn(uint id, InfectionSide side)
        {
            Spawns.Add((id, side));
            Join(id, side);
        }
        public void Equip(InfectionSpawn spawn) => Loadouts.Add(spawn);
    }


    [Fact]
    public void Ability_Infection_Ability_SameSeatAndMovementService()
    {
        var host = new Host();
        var runtime = new InfectionRuntime(host, host, host, new InfectionTuning(GuardPercent: 40), _ => { });
        var movement = new MovementModifierService();
        var roles = new AbilityRoleCoordinator(AbilityRoleRegistry.Create(new AbilityRoleSettings()), movement);
        foreach (var role in new[] { "tank", "glass_cannon", "tank", "glass_cannon" })
        {
            var seat = new AbilitySeatState(new AbilitySyncSeat
            {
                PlayerId = "same",
                SteamId = "76561198000050001",
                RosterTeam = "A",
                InitialSide = "CT",
                AbilityId = role
            }, AbilityDefinitionCatalog.CreateProduction().Get(role));
            roles.BindSeats([seat]);
            seat.BeginLife("new");
            var player = roles.GetPlayer("same")!;
            roles.OnSpawn(player, 100);
            Assert.Equal(role == "tank" ? 200 : 10, player.BaseHealth);
            Assert.Equal(role == "tank" ? .9 : 1, movement.GetCombined("same"));
            roles.Balance.GrantTemporaryHealth(player, 40, DateTimeOffset.UnixEpoch);
            roles.ClearAll();
            Assert.Equal(0, player.TemporaryHealth);
            Assert.Equal(1, movement.GetCombined("same"));
            host.Join(1, InfectionSide.Guard);
            host.Join(2, InfectionSide.Infected);
            host.Join(3, InfectionSide.Infected);
            runtime.Start();
            runtime.NativeRoundStarted(0);
            runtime.Pulse(1, .1);
            runtime.Pulse(2, .2);
            host.Kill(2);
            runtime.Death(3, .3, 2, 1, InfectionKillCause.Combat);
            runtime.Stop();
            runtime.Pulse(4, 4);
            Assert.Empty(host.Spawns);
            Assert.Null(runtime.Round);
        }
    }
    [Fact]
    public void CleanupFault_Conversion_Disconnect_Restart()
    {
        var host = new Host();
        var fail = false;
        var runtime = new InfectionRuntime(host, host, host, new InfectionTuning(GuardPercent: 40), _ => { })
        {
            RoundClosing = () => { if (fail) throw new InvalidOperationException("cleanup"); }
        };
        for (int i = 0; i < 40; i++)
        {
            var t = 20 * i;
            for (uint id = 1; id <= 5; id++) host.Join(id, id <= 2 ? InfectionSide.Guard : InfectionSide.Infected);
            host.Spawns.Clear();
            host.Loadouts.Clear();
            runtime.Start();
            runtime.NativeRoundStarted(t);
            runtime.Pulse(t + 1, t + .1);
            runtime.Pulse(t + 2, t + .2);
            Assert.Equal(5, host.Loadouts.Count);
            host.Kill(1);
            runtime.Death(t + 3, t + .3, 1, 3, InfectionKillCause.Combat);
            host.Kill(4);
            runtime.Death(t + 3, t + .3, 4, 2, InfectionKillCause.Combat);
            host.Roster.Remove(4);
            runtime.Disconnected(t + 3, t + .3, 4);
            runtime.Pulse(t + 4, t + 2.4);
            Assert.Equal((1u, InfectionSide.Infected), Assert.Single(host.Spawns));
            fail = i % 2 == 0;
            if (fail) Assert.Throws<InvalidOperationException>(runtime.Stop);
            else runtime.Stop();
            Assert.False(runtime.Active);
            Assert.False(runtime.TeamsLocked);
            Assert.Empty(runtime.Live());
            runtime.Pulse(t + 5, t + 9);
            Assert.Equal(5, host.Loadouts.Count);
            runtime.Stop();
        }
    }
}
