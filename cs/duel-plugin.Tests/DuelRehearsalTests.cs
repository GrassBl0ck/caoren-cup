using CaorenCup.Contracts;
using Xunit;

namespace CaorenDuel.Tests;

public sealed class DuelRehearsalTests
{
    [Fact]
    public void Preparing_weapons_and_scoring_never_invokes_the_bound_duel()
    {
        int calls = 0;
        GameModeResult Invoked() { calls++; return GameModeResult.Fail("real hook"); }
        var provider = new DuelGameModeProvider(Invoked, _ => Invoked(), _ => Invoked(), Invoked, (_, _, _) => calls++);
        for (int i = 0; i < 100 && !provider.Preparation.Complete; i++)
            provider.Preparation.Advance("preview");
        Assert.True(provider.Preparation.Complete);
        Assert.Equal(0, calls);
        Assert.False(provider.Preparation.Advance("next"));
    }
}
