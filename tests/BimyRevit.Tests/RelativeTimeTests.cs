using BimyRevit.UI;
using Xunit;

namespace BimyRevit.Tests;

public class RelativeTimeTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void SaysSoWhenThereIsNoTimestamp()
        => Assert.Equal("at an unknown time", RelativeTime.Ago(null, Now));

    [Theory]
    [InlineData(0, "just now")]
    [InlineData(30, "just now")]
    [InlineData(60, "1 min ago")]
    [InlineData(59 * 60, "59 min ago")]
    [InlineData(60 * 60, "1 h ago")]
    [InlineData(23 * 3600, "23 h ago")]
    [InlineData(25 * 3600, "yesterday")]
    [InlineData(47 * 3600, "yesterday")]
    [InlineData(3 * 86400, "3 days ago")]
    [InlineData(29 * 86400, "29 days ago")]
    public void CountsBackwardsInTheUnitsPeopleUse(int secondsAgo, string expected)
        => Assert.Equal(expected, RelativeTime.Ago(Now.AddSeconds(-secondsAgo), Now));

    [Fact]
    public void FallsBackToADateOnceRelativeStopsHelping()
    {
        // Noon UTC, so no time zone the tests might run in moves the date.
        var when = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);
        using var culture = CultureScope.Invariant();
        Assert.Equal("1 Jun 2026", RelativeTime.Ago(when, Now));
    }

    [Fact]
    public void TreatsAFutureTimestampAsClockSkewRatherThanAPrediction()
        => Assert.Equal("just now", RelativeTime.Ago(Now.AddHours(3), Now));
}
