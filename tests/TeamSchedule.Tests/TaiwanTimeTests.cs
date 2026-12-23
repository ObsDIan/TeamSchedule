using TeamSchedule.Services;

namespace TeamSchedule.Tests;

public class TaiwanTimeTests
{
    [Theory]
    [InlineData("2026-12-22T15:59:59Z", "2026-12-22")]
    [InlineData("2026-12-22T16:00:00Z", "2026-12-23")]
    [InlineData("2026-12-31T23:30:00Z", "2027-01-01")]
    [InlineData("2026-12-23T00:30:00+08:00", "2026-12-23")]
    [InlineData("2026-12-22T11:30:00-05:00", "2026-12-23")]
    public void Date_changes_at_midnight_in_taiwan(string time, string expected) =>
        Assert.Equal(DateTime.Parse(expected), TaiwanTime.DateOf(DateTimeOffset.Parse(time)));
}
