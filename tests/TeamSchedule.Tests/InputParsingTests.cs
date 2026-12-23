using TeamSchedule.Controllers;
using TeamSchedule.Services;

namespace TeamSchedule.Tests;

public class InputParsingTests
{
    [Theory]
    [InlineData("2026-08-15", null, null)]
    [InlineData("2026-08-15 00:00", "00:00", null)]
    [InlineData("2026-08-15 00:00~02:00", "00:00", "02:00")]
    [InlineData("2026-08-15 14:00～17:30", "14:00", "17:30")]
    [InlineData("2026-08-15 22:00~02:00", "22:00", "02:00")]
    [InlineData("2026-08-15 ~ 17:00", null, "17:00")]
    public void Parses_candidate_input(string input, string? start, string? end)
    {
        var result = TeamController.ParseCandidateInput(input);

        Assert.NotNull(result);
        Assert.Equal(new DateTime(2026, 8, 15), result.Date);
        Assert.Equal(start is null ? null : TimeSpan.Parse(start), result.StartTime);
        Assert.Equal(end is null ? null : TimeSpan.Parse(end), result.EndTime);
    }

    [Theory]
    [InlineData("不是日期")]
    [InlineData("2026-13-01")]
    [InlineData("2026-08-15 14:00~17")]
    [InlineData("2026-08-15 14:00~-01:00")]
    [InlineData("2026-08-15 14:00~15:00~16:00")]
    public void Rejects_invalid_candidate_input(string input) =>
        Assert.Null(TeamController.ParseCandidateInput(input));

    [Theory]
    [InlineData(null, null, 2026, 12)]
    [InlineData(2027, 2, 2027, 2)]
    [InlineData(null, 3, 2026, 3)]
    [InlineData(2026, 13, 2026, 12)]
    [InlineData(2026, 0, 2026, 12)]
    [InlineData(0, 5, 2026, 12)]
    [InlineData(9999, 12, 2026, 12)]
    public void Resolves_calendar_month(int? year, int? month, int expectedYear, int expectedMonth) =>
        Assert.Equal((expectedYear, expectedMonth),
            CalendarMonthResolver.Resolve(year, month, new DateTime(2026, 12, 23)));
}
