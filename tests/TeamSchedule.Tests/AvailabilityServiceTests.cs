using TeamSchedule.Models;
using TeamSchedule.Services;
using TeamSchedule.ViewModels;

namespace TeamSchedule.Tests;

public sealed class AvailabilityServiceTests : IDisposable
{
    // 固定用下個月 15 日，避免落在過去日期或月曆邊界
    private static readonly DateTime Day =
        new DateTime(TaiwanTime.Today.Year, TaiwanTime.Today.Month, 15).AddMonths(1);

    private readonly TestDatabase _db = new();

    public void Dispose() => _db.Dispose();

    private static Dictionary<int, AvailabilityStatus> EveryDay(AvailabilityStatus status) =>
        Enumerable.Range(0, 7).ToDictionary(d => d, _ => status);

    private async Task ConfirmAsync(string userId, long teamId, string title, TimeSpan? start = null, TimeSpan? end = null)
    {
        var (activityId, ids) = await _db.AddActivityAsync(userId, teamId, title,
            new ActivityCandidateDateInput { Date = Day, StartTime = start, EndTime = end });
        await _db.TeamAsync(s => s.RespondActivityAsync(userId, activityId, ids[0], ActivityResponseStatus.Join));
        await _db.TeamAsync(s => s.ConfirmActivityAsync(userId, activityId, ids[0]));
    }

    /// <summary>單日查詢、個人月曆與團隊月曆各有一份判定邏輯，三者必須一致。</summary>
    private async Task AssertStatusEverywhereAsync(string userId, long teamId, AvailabilityStatus? expected, DateTime? on = null)
    {
        var date = on ?? Day;
        Assert.Equal(expected, await _db.AvailabilityAsync(s => s.GetFinalStatusAsync(userId, date)));

        var personal = await _db.AvailabilityAsync(s => s.GetPersonalCalendarMonthAsync(userId, date.Year, date.Month));
        Assert.Equal(expected, personal.Days.Single(d => d.Date == date).Availability.Status);

        var team = await _db.AvailabilityAsync(s => s.GetTeamCalendarMonthAsync(teamId, date.Year, date.Month, userId));
        Assert.Equal(expected, team.Days.Single(d => d.Date == date).MyStatus);
    }

    [Fact]
    public async Task Status_follows_priority_activity_then_override_then_weekly_then_unset()
    {
        await _db.AddUsersAsync("u");
        var teamId = await _db.AddTeamAsync("u");
        await AssertStatusEverywhereAsync("u", teamId, null);

        await _db.AvailabilityAsync(s => s.SaveWeeklyAvailabilityAsync("u", EveryDay(AvailabilityStatus.Maybe), null));
        await AssertStatusEverywhereAsync("u", teamId, AvailabilityStatus.Maybe);

        await _db.AvailabilityAsync(s => s.SetDateOverrideAsync("u", Day, AvailabilityStatus.Available));
        await AssertStatusEverywhereAsync("u", teamId, AvailabilityStatus.Available);

        await ConfirmAsync("u", teamId, "活動");
        await AssertStatusEverywhereAsync("u", teamId, AvailabilityStatus.Busy);
    }

    [Fact]
    public async Task Holiday_default_applies_only_to_days_off_and_yields_to_override()
    {
        var holiday = new DateTime(2026, 12, 25);
        var ordinaryDay = new DateTime(2026, 12, 24);
        var makeupWorkday = new DateTime(2025, 2, 8);
        await _db.AddUsersAsync("u", "other");
        var teamId = await _db.AddTeamAsync("u", "other");
        await _db.AvailabilityAsync(s => s.SaveWeeklyAvailabilityAsync("other", EveryDay(AvailabilityStatus.Busy), null));

        await _db.AvailabilityAsync(s => s.SaveWeeklyAvailabilityAsync("u", EveryDay(AvailabilityStatus.Busy), AvailabilityStatus.Available));
        await AssertStatusEverywhereAsync("u", teamId, AvailabilityStatus.Available, holiday);
        await AssertStatusEverywhereAsync("u", teamId, AvailabilityStatus.Busy, ordinaryDay);
        await AssertStatusEverywhereAsync("u", teamId, AvailabilityStatus.Busy, makeupWorkday);
        await AssertStatusEverywhereAsync("other", teamId, AvailabilityStatus.Busy, holiday);

        await _db.AvailabilityAsync(s => s.SetDateOverrideAsync("u", holiday, AvailabilityStatus.Maybe));
        await AssertStatusEverywhereAsync("u", teamId, AvailabilityStatus.Maybe, holiday);

        await _db.AvailabilityAsync(s => s.SetDateOverrideAsync("u", holiday, null));
        await _db.AvailabilityAsync(s => s.SaveWeeklyAvailabilityAsync("u", EveryDay(AvailabilityStatus.Busy), null));
        await AssertStatusEverywhereAsync("u", teamId, AvailabilityStatus.Busy, holiday);
    }

    [Fact]
    public async Task Removing_override_falls_back_to_weekly()
    {
        await _db.AddUsersAsync("u");
        var teamId = await _db.AddTeamAsync("u");
        await _db.AvailabilityAsync(s => s.SaveWeeklyAvailabilityAsync("u", EveryDay(AvailabilityStatus.Maybe), null));
        await _db.AvailabilityAsync(s => s.SetDateOverrideAsync("u", Day, AvailabilityStatus.Busy));

        await _db.AvailabilityAsync(s => s.SetDateOverrideAsync("u", Day, null));

        await AssertStatusEverywhereAsync("u", teamId, AvailabilityStatus.Maybe);
    }

    [Fact]
    public async Task Personal_calendar_lists_same_day_activities_in_time_order()
    {
        await _db.AddUsersAsync("u");
        var teamId = await _db.AddTeamAsync("u");
        await ConfirmAsync("u", teamId, "晚", TimeSpan.FromHours(14));
        await ConfirmAsync("u", teamId, "早", TimeSpan.FromHours(9));

        var model = await _db.AvailabilityAsync(s => s.GetPersonalCalendarMonthAsync("u", Day.Year, Day.Month));

        Assert.Equal(["早", "晚"], model.Days.Single(d => d.Date == Day).Availability.Activities.Select(a => a.Title));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(AvailabilityStatus.Available)]
    [InlineData(AvailabilityStatus.Maybe)]
    [InlineData(AvailabilityStatus.Busy)]
    public async Task Timed_activity_keeps_day_status_and_marks_partly_busy(AvailabilityStatus? status)
    {
        await _db.AddUsersAsync("u", "other");
        var teamId = await _db.AddTeamAsync("u", "other");
        await _db.AvailabilityAsync(s => s.SetDateOverrideAsync("u", Day, status));
        await ConfirmAsync("u", teamId, "活動", TimeSpan.FromHours(14), TimeSpan.FromHours(17));

        await AssertStatusEverywhereAsync("u", teamId, status);
        var team = await _db.AvailabilityAsync(s => s.GetTeamCalendarMonthAsync(teamId, Day.Year, Day.Month));
        Assert.Equal(status == AvailabilityStatus.Busy ? 0 : 1, team.Days.Single(d => d.Date == Day).PartlyBusyCount);

        await ConfirmAsync("u", teamId, "整天活動");
        await AssertStatusEverywhereAsync("u", teamId, AvailabilityStatus.Busy);
        team = await _db.AvailabilityAsync(s => s.GetTeamCalendarMonthAsync(teamId, Day.Year, Day.Month));
        Assert.Equal(0, team.Days.Single(d => d.Date == Day).PartlyBusyCount);
    }

    [Theory]
    // 後兩欄為另一個時段的日期差與是否重疊
    [InlineData("14:00", "17:00", "16:00", "18:00", 0, true)]
    [InlineData("14:00", "17:00", "15:00", "16:00", 0, true)]
    [InlineData("14:00", "17:00", "13:00", "18:00", 0, true)]
    [InlineData("14:00", "17:00", "17:00", "18:00", 0, false)]
    [InlineData("14:00", "17:00", "12:00", "14:00", 0, false)]
    [InlineData("14:00", "17:00", "14:00", "17:00", 1, false)]
    [InlineData("14:00", "17:00", null, null, 0, true)]
    [InlineData("14:00", "17:00", null, null, 1, false)]
    [InlineData(null, null, "09:00", "10:00", 0, true)]
    [InlineData("14:00", null, "14:30", "16:00", 0, true)]
    [InlineData("14:00", null, "15:00", "16:00", 0, false)]
    [InlineData("14:00", "17:00", "13:00", null, 0, false)]
    [InlineData("14:00", "17:00", "13:30", null, 0, true)]
    [InlineData("22:00", "02:00", "23:00", "23:30", 0, true)]
    [InlineData("22:00", "02:00", "01:00", "03:00", 0, false)]
    [InlineData("22:00", "02:00", "01:00", "03:00", 1, true)]
    [InlineData("22:00", "02:00", "02:00", "03:00", 1, false)]
    [InlineData("22:00", "00:00", "00:00", "01:00", 1, false)]
    [InlineData("22:00", "02:00", null, null, 1, true)]
    [InlineData("22:00", "02:00", "23:00", "01:00", -1, false)]
    public void Overlap_rules(string? start, string? end, string? otherStart, string? otherEnd, int otherDayOffset, bool expected)
    {
        static TimeSpan? Time(string? text) => text == null ? null : TimeSpan.Parse(text);
        var slot = new TimeSlot(Day, Time(start), Time(end));
        var other = new TimeSlot(Day.AddDays(otherDayOffset), Time(otherStart), Time(otherEnd));

        Assert.Equal(expected, slot.Overlaps(other));
        Assert.Equal(expected, other.Overlaps(slot));
    }

    [Fact]
    public async Task Overnight_activity_also_occupies_the_next_day()
    {
        await _db.AddUsersAsync("u");
        var teamId = await _db.AddTeamAsync("u");
        await ConfirmAsync("u", teamId, "夜唱", TimeSpan.FromHours(22), TimeSpan.FromHours(2));

        var texts = new List<string>();
        foreach (var date in new[] { Day.AddDays(-1), Day, Day.AddDays(1), Day.AddDays(2) })
        {
            var days = await _db.AvailabilityAsync(s => s.GetDaysAsync("u", [date]));
            var team = await _db.AvailabilityAsync(s => s.GetTeamCalendarMonthAsync(teamId, Day.Year, Day.Month));
            Assert.Equal(days[date].Activities.Count, team.Days.Single(d => d.Date == date).PartlyBusyCount);
            texts.Add(string.Join(",", days[date].Activities.Select(a => a.TimeTextOn(date))));
        }

        Assert.Equal(["", "22:00~隔日02:00", "前日22:00~02:00", ""], texts);
    }

    [Fact]
    public async Task Activity_ending_at_midnight_leaves_the_next_day_free()
    {
        await _db.AddUsersAsync("u");
        var teamId = await _db.AddTeamAsync("u");
        await ConfirmAsync("u", teamId, "晚餐", TimeSpan.FromHours(20), TimeSpan.Zero);

        var days = await _db.AvailabilityAsync(s => s.GetDaysAsync("u", [Day, Day.AddDays(1)]));

        Assert.Single(days[Day].Activities);
        Assert.Empty(days[Day.AddDays(1)].Activities);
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
            _db.AvailabilityAsync(s => s.SaveWeeklyAvailabilityAsync("u", incomplete, null)));
    }
}
