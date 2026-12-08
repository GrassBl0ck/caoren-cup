using CaorenCup.Gamemodes.Infection;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class InfectionWorldPhaseTests
{
    [Fact]
    public void A_pause_does_not_start_a_new_map()
    {
        var phase = new InfectionWorldPhase();
        phase.MapStarted();

        Assert.True(phase.ObserveWorldUpdate(true));
        Assert.False(phase.ObserveWorldUpdate(false));
        Assert.True(phase.ObserveWorldUpdate(true));
        Assert.Equal(1L, phase.Epoch);
    }

    [Fact]
    public void A_late_simulating_frame_cannot_reopen_an_ended_map()
    {
        var phase = new InfectionWorldPhase();
        phase.MapStarted();
        Assert.True(phase.ObserveWorldUpdate(true));

        phase.MapEnded();
        Assert.False(phase.ObserveWorldUpdate(true));
        Assert.False(phase.Live);
        Assert.Equal(1L, phase.Epoch);

        phase.MapStarted();
        Assert.False(phase.Live);
        Assert.Equal(2L, phase.Epoch);
        Assert.True(phase.ObserveWorldUpdate(true));
    }
}
