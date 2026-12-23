using TeamSchedule.Models;
using TeamSchedule.ViewModels;

namespace TeamSchedule.Tests;

public sealed class AvailabilityServiceTests : IDisposable
{
    // 固定用下個月 15 日，避免落在過去日期或月曆邊界
    private static readonly DateTime Day =
        new DateTime(DateTime.Today.Year, DateTime.Today.Month, 15).AddMonths(1);

    private readonly TestDatabase _db = new();

    public void Dispose() => _db.Dispose();

    private static Dictionary<int, AvailabilityStatus> EveryDay(AvailabilityStatus status) =>
        Enumerable.Range(0, 7).ToDictionary(d => d, _ => status);

    private async Task ConfirmAsync(string userId, long teamId, string title, TimeSpan? start = null)
    {
        var (activityId, ids) = await _db.AddActivityAsync(userId, teamId, title,
            new ActivityCandidateDateInput { Date = Day, StartTime = start });
        await _db.TeamAsync(s => s.RespondActivityAsync(userId, activityId, ids[0], ActivityResponseStatus.Join));
        await _db.TeamAsync(s => s.ConfirmActivityAsync(userId, activityId, ids[0]));
    }

    /// <summary>單日查詢、個人月曆與團隊月曆各有一份判定邏輯，三者必須一致。</summary>
    private async Task AssertStatusEverywhereAsync(string userId, long teamId, AvailabilityStatus? expected)
    {
        Assert.Equal(expected, await _db.AvailabilityAsync(s => s.GetFinalStatusAsync(userId, Day)));

        var personal = await _db.AvailabilityAsync(s => s.GetPersonalCalendarMonthAsync(userId, Day.Year, Day.Month));
        Assert.Equal(expected, personal.Days.Single(d => d.Date == Day).Status);

        var team = await _db.AvailabilityAsync(s => s.GetTeamCalendarMonthAsync(teamId, Day.Year, Day.Month, userId));
        Assert.Equal(expected, team.Days.Single(d => d.Date == Day).MyStatus);
    }

    [Fact]
    public async Task Status_follows_priority_activity_then_override_then_weekly_then_unset()
    {
        await _db.AddUsersAsync("u");
        var teamId = await _db.AddTeamAsync("u");
        await AssertStatusEverywhereAsync("u", teamId, null);

        await _db.AvailabilityAsync(s => s.SaveWeeklyAvailabilityAsync("u", EveryDay(AvailabilityStatus.Maybe)));
        await AssertStatusEverywhereAsync("u", teamId, AvailabilityStatus.Maybe);

        await _db.AvailabilityAsync(s => s.SetDateOverrideAsync("u", Day, AvailabilityStatus.Available));
        await AssertStatusEverywhereAsync("u", teamId, AvailabilityStatus.Available);

        await ConfirmAsync("u", teamId, "活動");
        await AssertStatusEverywhereAsync("u", teamId, AvailabilityStatus.Busy);
    }

    [Fact]
    public async Task Removing_override_falls_back_to_weekly()
    {
        await _db.AddUsersAsync("u");
        var teamId = await _db.AddTeamAsync("u");
        await _db.AvailabilityAsync(s => s.SaveWeeklyAvailabilityAsync("u", EveryDay(AvailabilityStatus.Maybe)));
        await _db.AvailabilityAsync(s => s.SetDateOverrideAsync("u", Day, AvailabilityStatus.Busy));

        await _db.AvailabilityAsync(s => s.SetDateOverrideAsync("u", Day, null));

        await AssertStatusEverywhereAsync("u", teamId, AvailabilityStatus.Maybe);
    }

    [Fact]
    public async Task Personal_calendar_joins_same_day_activities_in_time_order()
    {
        await _db.AddUsersAsync("u");
        var teamId = await _db.AddTeamAsync("u");
        await ConfirmAsync("u", teamId, "晚", TimeSpan.FromHours(14));
        await ConfirmAsync("u", teamId, "早", TimeSpan.FromHours(9));

        var model = await _db.AvailabilityAsync(s => s.GetPersonalCalendarMonthAsync("u", Day.Year, Day.Month));

        Assert.Equal("早、晚", model.Days.Single(d => d.Date == Day).ConfirmedActivityTitle);
    }

    [Fact]
    public async Task Team_calendar_counts_each_member_once()
    {
        await _db.AddUsersAsync("a", "b", "c", "d");
        var teamId = await _db.AddTeamAsync("a", "b", "c", "d");
        await _db.AvailabilityAsync(s => s.SetDateOverrideAsync("a", Day, AvailabilityStatus.Available));
        await _db.AvailabilityAsync(s => s.SetDateOverrideAsync("b", Day, AvailabilityStatus.Busy));
        await _db.AvailabilityAsync(s => s.SetDateOverrideAsync("c", Day, AvailabilityStatus.Maybe));

        var model = await _db.AvailabilityAsync(s => s.GetTeamCalendarMonthAsync(teamId, Day.Year, Day.Month));

        var day = model.Days.Single(d => d.Date == Day);
        Assert.Equal((1, 1, 1, 1, 4),
            (day.AvailableCount, day.BusyCount, day.MaybeCount, day.UnsetCount, day.TotalMemberCount));
        Assert.Equal(25, day.AvailablePercent);
    }

    [Fact]
    public async Task Weekly_settings_must_cover_all_seven_days()
    {
        await _db.AddUsersAsync("u");
        var incomplete = EveryDay(AvailabilityStatus.Busy);
        incomplete.Remove(6);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            _db.AvailabilityAsync(s => s.SaveWeeklyAvailabilityAsync("u", incomplete)));
    }
}
