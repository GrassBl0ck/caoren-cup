using CaorenCup.Contracts;
using CaorenCup.Gamemodes.Infection;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class InfectionModeTests
{
    [Theory]
    [InlineData("deathmatch", 2, true)]
    [InlineData("deathmatch", 1, false)]
    [InlineData("deathmatch", null, false)]
    [InlineData("warmup", 2, false)]
    [InlineData(null, 2, false)]
    [InlineData(null, 0, true)]
    public void Reserve_ammo_is_allowed_only_during_deathmatch_preflight(string? waitingMode, int? ammo, bool allowed)
    {
        Assert.Equal(allowed, InfectionEquipmentCss.AmmoModeAllowed(ammo, waitingMode));
    }

    [Fact]
    public void Five_minute_deadline_is_measured_from_round_start_not_mode_start()
    {
        var round = new InfectionRound([1], [2, 3], 20);
        round.Advance(10, 319.999);
        round.Advance(11, 320);
        Assert.Null(round.Result);
        round.Advance(12, 320.016);
        Assert.Equal(InfectionResult.GuardsByTime, round.Result);
    }

    [Fact]
    public void Effective_kills_shorten_the_clock_once_per_death_without_ending_at_a_quota()
    {
        var round = new InfectionRound([1], [2, 3], 0);
        round.Advance(1, 1);
        Assert.True(round.Death(2, 1, InfectionKillCause.Combat));
        Assert.False(round.Death(2, 1, InfectionKillCause.Combat));
        round.Advance(2, 2);
        Assert.Null(round.Result);
        round.Death(3, 1, InfectionKillCause.Combat);
        Assert.Null(round.Result);
        round.Advance(3, 3);
        Assert.Null(round.Result);
        Assert.Equal(299, round.Deadline);
        round.Advance(4, 299);
        round.Advance(5, 299.016);
        Assert.Equal(InfectionResult.GuardsByTime, round.Result);
        Assert.Equal(2, round.Kills);
    }

    [Fact]
    public void Killing_the_last_guard_wins_for_infected_without_waiting_for_conversion_spawn()
    {
        var round = new InfectionRound([1], [2, 3], 0);
        round.Advance(1, 1);
        round.Death(1, 2, InfectionKillCause.Combat);
        Assert.Equal(InfectionSide.Infected, round.Side(1));
        Assert.True(round.IsDead(1));
        round.Advance(2, 2);
        Assert.Equal(InfectionResult.Infected, round.Result);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Last_guard_death_beats_shortened_and_normal_deadline_in_the_same_tick(bool guardDiesFirst, bool deadline)
    {
        var round = new InfectionRound([1], [2, 3], 0);
        round.Advance(1, deadline ? 300 : 299.75);
        if (guardDiesFirst) round.Death(1, 2, InfectionKillCause.Combat);
        round.Death(2, 1, InfectionKillCause.Combat);
        if (!guardDiesFirst) round.Death(1, 2, InfectionKillCause.Combat);
        Assert.Null(round.Result);
        round.Advance(2, deadline ? 300.016 : 299.766);
        Assert.Equal(InfectionResult.Infected, round.Result);
        Assert.Equal(1, round.Kills);
        round.Advance(3, 310);
        Assert.Equal(InfectionResult.Infected, round.Result);
    }

    [Fact]
    public void Later_tick_death_cannot_overturn_a_committed_guard_win()
    {
        var round = new InfectionRound([1], [2, 3], 0);
        round.Advance(1, 299.5);
        round.Death(2, 1, InfectionKillCause.Combat);
        Assert.False(round.CanRespawn);
        round.Advance(2, 299.516);
        Assert.False(round.Death(1, 3, InfectionKillCause.Combat));
        Assert.Equal(InfectionResult.GuardsByTime, round.Result);
    }

    [Fact]
    public void Only_guard_combat_against_infected_scores()
    {
        var round = new InfectionRound([1, 8], [2, 3, 4, 5, 6, 7, 9], 0);
        round.Advance(1, 1);
        round.Death(2, 3, InfectionKillCause.Combat); // T on T
        round.Death(3, 3, InfectionKillCause.Combat); // suicide
        round.Death(4, 1, InfectionCombat.Classify("world"));
        round.Death(5, 8, InfectionKillCause.Event);
        round.Death(6, 99, InfectionKillCause.Combat); // non-participant
        round.Death(7, null, InfectionKillCause.Combat);
        round.Death(1, 8, InfectionKillCause.Combat); // CT on CT, still becomes T
        round.Advance(2, 2);
        round.Death(9, 1, InfectionKillCause.Combat); // converted CT projectile in a later tick
        round.Advance(3, 3);
        Assert.Equal(0, round.Kills);
        Assert.Equal(300, round.Deadline);
        Assert.Null(round.Result);
        Assert.Equal(InfectionKillCause.Combat, InfectionCombat.Classify("weapon_m4a1"));
        Assert.Equal(InfectionKillCause.Other, InfectionCombat.Classify("c4"));
        Assert.Equal(InfectionKillCause.Other, InfectionCombat.Classify("fall"));
    }

    [Fact]
    public void Last_guard_disconnect_is_void_not_a_conversion_or_timeout_win()
    {
        var round = new InfectionRound([1, 2], [3, 4, 5], 0);
        round.Advance(1, 299);
        round.Disconnect(1);
        round.Advance(2, 300);
        Assert.Null(round.Result);
        round.Death(3, 2, InfectionKillCause.Combat);
        round.Disconnect(2);
        round.Advance(3, 301);
        Assert.Equal(InfectionResult.Void, round.Result);
        Assert.Equal(InfectionSide.Observer, round.Side(2));
    }

    [Fact]
    public void Mode_contract_limits_map_and_rejects_engine_cvar_overrides()
    {
        var descriptor = InfectionModePolicy.Descriptor;
        Assert.True(typeof(ICaorenCupLocalGameModeProvider).IsAssignableFrom(typeof(InfectionPlugin)));
        Assert.Equal("infection", descriptor.Id);
        Assert.Null(descriptor.RequiredMap);
        Assert.False(descriptor.SupportsMap("de_unknown"));
        foreach (var map in InfectionStockMaps.All)
        {
            var start = new GameModeStartRequest("infection", map, 15, new Dictionary<string, string>());
            Assert.True(descriptor.SupportsMap(map));
            Assert.True(InfectionModePolicy.Validate(start, map, new()).Success);
            Assert.False(InfectionModePolicy.Validate(start with { MapName = null }, map, new()).Success);
        }
        Assert.Equal("CaorenCupGamemode_Infection", descriptor.ModuleKey);
        Assert.False(descriptor.SupportsMap("de_dust2_workshop"));
        Assert.All(descriptor.Cvars, c => Assert.True(c.RestoreOnStop && !c.WebEditable && !c.GameEditable));
        var maxRounds = Assert.Single(descriptor.Cvars, c => c.Name == "mp_maxrounds");
        Assert.True(int.TryParse(maxRounds.DefaultValue, out var nativeLimit) && nativeLimit > 0);
        var values = new Dictionary<string, string> { ["mp_give_player_c4"] = "1" };
        Assert.False(GameModeCvarValidator.Validate(descriptor, values, webSource: true).Success);
        Assert.False(GameModeCvarValidator.Validate(descriptor, values, webSource: false).Success);
        var request = new GameModeStartRequest("infection", "de_dust2", 15, new Dictionary<string, string>());
        Assert.False(InfectionModePolicy.Validate(request, "de_mirage", new()).Success);
        Assert.False(InfectionModePolicy.Validate(request with { Overrides = values }, "de_dust2", new()).Success);
        Assert.False(InfectionModePolicy.Validate(request, "de_dust2", new(GuardPercent: 0)).Success);
        Assert.True(InfectionModePolicy.Validate(request, "de_dust2", new()).Success);
    }
}
