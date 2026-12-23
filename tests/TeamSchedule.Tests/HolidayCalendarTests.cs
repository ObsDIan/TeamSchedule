using TeamSchedule.Services;

namespace TeamSchedule.Tests;

public class HolidayCalendarTests
{
    [Theory]
    [InlineData("2026-10-10", "國慶日", true)]
    [InlineData("2026-10-09", "補假", true)]
    [InlineData("2027-02-05", "農曆除夕", true)]
    [InlineData("2025-02-08", "補行上班", false)]
    public void Finds_holidays_and_makeup_workdays(string date, string name, bool isDayOff) =>
        Assert.Equal(new Holiday(name, isDayOff), HolidayCalendar.Find(DateTime.Parse(date).AddHours(9)));

    [Theory]
    [InlineData("2026-12-23")]
    [InlineData("2026-12-26")]
    [InlineData("2099-01-01")]
    public void Returns_null_for_ordinary_or_unknown_dates(string date) =>
        Assert.Null(HolidayCalendar.Find(DateTime.Parse(date)));

    [Fact]
    public async Task Both_calendars_mark_holidays_without_changing_status()
    {
        using var db = new TestDatabase();
        await db.AddUsersAsync("u");
        var teamId = await db.AddTeamAsync("u");
        var date = new DateTime(2026, 12, 25);

        var personal = await db.AvailabilityAsync(s => s.GetPersonalCalendarMonthAsync("u", 2026, 12));
        var team = await db.AvailabilityAsync(s => s.GetTeamCalendarMonthAsync(teamId, 2026, 12, "u"));

        var personalDay = personal.Days.Single(d => d.Date == date);
        var teamDay = team.Days.Single(d => d.Date == date);
        Assert.Equal("行憲紀念日", personalDay.Holiday?.Name);
        Assert.Equal("行憲紀念日", teamDay.Holiday?.Name);
        Assert.Null(personalDay.Availability.Status);
        Assert.Equal(1, teamDay.UnsetCount);
    }
}
