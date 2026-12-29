using CS2_SimpleAdmin;
using Xunit;

namespace CaorenCup.Admin.Tests;

public sealed class PenaltyDurationTests
{
    [Theory]
    [InlineData("0", 0)]
    [InlineData("15", 15)]
    [InlineData("1H30m", 90)]
    [InlineData("1mo 2d", 46080)]
    [InlineData("1y1w", 535680)]
    public void Accepts_minutes_and_compound_durations(string input, int expected)
    {
        Assert.True(PenaltyDuration.TryParse(input, out var minutes));
        Assert.Equal(expected, minutes);
    }

    [Theory]
    [InlineData("")]
    [InlineData("-1")]
    [InlineData("0m")]
    [InlineData("1x")]
    [InlineData("1h!")]
    [InlineData("1h30")]
    [InlineData("2147483647m1m")]
    [InlineData("999999999999d")]
    [InlineData("100000y")]
    public void Rejects_invalid_durations_instead_of_using_permanent_or_partial_values(string input)
    {
        Assert.False(PenaltyDuration.TryParse(input, out _));
    }
}
