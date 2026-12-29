using CS2_SimpleAdmin;
using Xunit;

namespace CaorenCup.Admin.Tests;

public sealed class AdminBallotTests
{
    [Fact]
    public void Rejects_empty_and_duplicate_options_before_opening_menus()
    {
        Assert.False(AdminBallot.IsValid([]));
        Assert.False(AdminBallot.IsValid(["A", " "]));
        Assert.False(AdminBallot.IsValid(["A", "A"]));
        Assert.True(AdminBallot.IsValid(["A", "B"]));
    }

    [Fact]
    public void Each_voter_can_choose_once_per_ballot()
    {
        var answers = new Dictionary<string, int> { ["A"] = 0, ["B"] = 0 };
        var ballot = new AdminBallot(answers);
        Assert.False(ballot.TryVote(1, "missing"));
        Assert.True(ballot.TryVote(1, "A"));
        Assert.False(ballot.TryVote(1, "B"));
        Assert.True(ballot.TryVote(2, "B"));
        Assert.Equal(1, answers["A"]);
        Assert.Equal(1, answers["B"]);

        var next = new AdminBallot(new() { ["A"] = 0 });
        Assert.True(next.TryVote(1, "A"));
    }
}
