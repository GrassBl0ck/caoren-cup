using CaorenCup.Gamemodes.Infection;
using Xunit;

namespace CaorenCup.GamePlugin.Tests;

public sealed class InfectionNativeC4TimingTests
{
    [Fact]
    public void Delayed_pulse_releases_the_bomb_without_abandoning_the_live_shockwave()
    {
        var clock = new TestClock();
        var effects = new RecordingEffects();
        var errors = new List<Exception>();
        var director = new InfectionEventDirector(effects, clock, _ => 0, errors.Add);
        var round = new InfectionRoundId(300);
        director.Open(round);
        director.Pulse(round, 60, accepting: true, paused: false);
        Assert.Equal(InfectionEventKind.C4, effects.Started?.Kind);

        clock.ElapsedMilliseconds = 19_250;
        director.Pulse(round, 79.25, accepting: true, paused: false);
        Assert.Equal(1, effects.Blasts);
        Assert.Equal(1, director.Hud?.SecondsLeft);

        clock.ElapsedMilliseconds = 20_250;
        director.Pulse(round, 80.25, accepting: true, paused: false);
        Assert.Equal(2, effects.Blasts);
        Assert.Equal(0, effects.Cleanups);
        Assert.Null(director.Hud);

        effects.NativeFinished = true;
        clock.ElapsedMilliseconds = 22_000;
        director.Pulse(round, 82, accepting: true, paused: false);
        Assert.Equal(1, effects.Cleanups);
        Assert.Empty(errors);
    }

    private sealed class TestClock : TimeProvider
    {
        internal long ElapsedMilliseconds;
        public override long TimestampFrequency => 1_000;
        public override long GetTimestamp() => ElapsedMilliseconds;
    }

    private sealed class RecordingEffects : IInfectionEventEffects
    {
        internal InfectionEventCue? Started;
        internal bool NativeFinished;
        internal int Blasts;
        internal int Cleanups;

        public void Start(InfectionEventCue cue, Func<bool> isCurrent) => Started = cue;
        public bool Maintain(InfectionEventCue cue) => true;
        public bool Blast(Func<bool> isCurrent, Func<double> elapsed)
        {
            Assert.True(isCurrent());
            Blasts++;
            return NativeFinished;
        }
        public void Clean() => Cleanups++;
    }
}
