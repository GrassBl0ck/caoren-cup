using CaorenCup.Gamemodes.Infection;
using CounterStrikeSharp.API.Modules.Utils;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class InfectionLoanTeamEventTests
{
    [Theory]
    [InlineData(CsTeam.CounterTerrorist, CsTeam.CounterTerrorist, false, false)]
    [InlineData(CsTeam.CounterTerrorist, CsTeam.Terrorist, false, true)]
    [InlineData(CsTeam.Terrorist, CsTeam.CounterTerrorist, false, true)]
    [InlineData(CsTeam.CounterTerrorist, CsTeam.CounterTerrorist, true, true)]
    public void Guard_life_boundary_comes_from_event_values_not_cached_team(
        CsTeam from, CsTeam to, bool disconnect, bool expected)
    {
        Assert.Equal(expected, InfectionLoanLife.TeamEventEndsGuardLife(
            (int)from, (int)to, (int)CsTeam.CounterTerrorist, disconnect));
    }
}
