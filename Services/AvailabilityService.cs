using Microsoft.EntityFrameworkCore;
using TeamSchedule.Data;
using TeamSchedule.Models;
using TeamSchedule.ViewModels;

namespace TeamSchedule.Services;

public class AvailabilityService(ApplicationDbContext context) : IAvailabilityService
{
    public async Task<AvailabilityStatus?> GetFinalStatusAsync(string userId, DateTime date)
    {
        var days = await GetDaysAsync(userId, [date]);
        return days[date.Date].Status;
    }

    public async Task<Dictionary<DateTime, DayAvailability>> GetDaysAsync(string userId, IReadOnlyCollection<DateTime> dates)
    {
        if (dates.Count == 0) return [];

        var resolve = await LoadResolverAsync([userId], dates.Min().Date, dates.Max().Date);
        return dates.Select(d => d.Date).Distinct().ToDictionary(d => d, d => resolve(userId, d));
    }

    /// <summary>一次載入多位使用者在日期範圍內（含首尾）的資料，傳回查詢單日狀態的函式。</summary>
    private async Task<Func<string, DateTime, DayAvailability>> LoadResolverAsync(IReadOnlyCollection<string> userIds, DateTime firstDate, DateTime lastDate)
    {
        var end = lastDate.AddDays(1);
        var activityStart = firstDate.AddDays(-1); // 前一天的活動可能跨午夜

        var activities = (await context.ActivityParticipants
            .Where(p => userIds.Contains(p.UserId) &&
                        p.ParticipationStatus == ParticipationStatus.Joined &&
                        p.Activity!.Status == ActivityStatus.Confirmed &&
                        p.Activity.FinalDate >= activityStart &&
                        p.Activity.FinalDate < end)
            .Select(p => new
            {
                p.UserId,
                Date = p.Activity!.FinalDate!.Value,
                p.Activity.Title,
                p.Activity.FinalStartTime,
                p.Activity.FinalEndTime
            })
            .ToListAsync())
            .Select(a => (a.UserId, Slot: new BusySlot(a.Title, a.Date.Date, a.FinalStartTime, a.FinalEndTime)))
            .OrderBy(a => a.Slot.StartAt)
            .SelectMany(a => DatesOf(a.Slot), (a, date) => (a.UserId, Date: date, a.Slot))
            .ToLookup(a => (a.UserId, a.Date), a => a.Slot);

        var overrides = await context.UserDateOverrides
            .AsNoTracking()
            .Where(o => userIds.Contains(o.UserId) && o.TargetDate >= firstDate && o.TargetDate < end)
            .ToDictionaryAsync(o => (o.UserId, o.TargetDate.Date));

        var holidayStatuses = await context.Users
            .Where(u => userIds.Contains(u.Id) && u.HolidayAvailabilityStatus != null)
            .ToDictionaryAsync(u => u.Id, u => u.HolidayAvailabilityStatus);

        var weekly = await context.UserWeeklyAvailabilities
            .Where(w => userIds.Contains(w.UserId))
            .ToDictionaryAsync(w => (w.UserId, w.DayOfWeek), w => w.AvailabilityStatus);

        return (userId, date) =>
        {
            AvailabilityStatus? status = null;
            string? note = null;
            if (overrides.TryGetValue((userId, date), out var dateOverride))
            {
                status = dateOverride.AvailabilityStatus;
                note = dateOverride.Note;
            }
            else if (IsDayOff(date) && holidayStatuses.TryGetValue(userId, out var holidayStatus)) status = holidayStatus;
            else if (weekly.TryGetValue((userId, (int)date.DayOfWeek), out var weeklyStatus)) status = weeklyStatus;

            return new DayAvailability(status, note, activities[(userId, date)].ToList());
        };
    }

    private static IEnumerable<DateTime> DatesOf(TimeSlot slot)
    {
        for (var date = slot.Date.Date; date < slot.EndAt; date = date.AddDays(1)) yield return date;
    }

    public async Task<Dictionary<int, AvailabilityStatus>> GetWeeklyAvailabilityAsync(string userId)
    {
        return await context.UserWeeklyAvailabilities
            .Where(w => w.UserId == userId)
            .ToDictionaryAsync(w => w.DayOfWeek, w => w.AvailabilityStatus);
    }

    public async Task<AvailabilityStatus?> GetHolidayAvailabilityAsync(string userId)
    {
        return await context.Users
            .Where(u => u.Id == userId)
            .Select(u => u.HolidayAvailabilityStatus)
            .FirstOrDefaultAsync();
    }

    // 補行上班日不算放假，仍套用每週預設
    private static bool IsDayOff(DateTime date) => HolidayCalendar.Find(date) is { IsDayOff: true };

    public async Task<CalendarMonthViewModel> GetPersonalCalendarMonthAsync(string userId, int year, int month)
    {
        var firstDayOfMonth = new DateTime(year, month, 1);
        var lastDayOfMonth = firstDayOfMonth.AddMonths(1).AddDays(-1);

        int previousDays = (int)firstDayOfMonth.DayOfWeek;
        var calendarStart = firstDayOfMonth.AddDays(-previousDays);

        int nextDays = 6 - (int)lastDayOfMonth.DayOfWeek;
        var calendarEnd = lastDayOfMonth.AddDays(nextDays);

        var resolve = await LoadResolverAsync([userId], calendarStart, calendarEnd);

        var model = new CalendarMonthViewModel
        {
            Year = year,
            Month = month
        };

        for (var date = calendarStart.Date; date <= calendarEnd.Date; date = date.AddDays(1))
        {
            model.Days.Add(new CalendarDayViewModel
            {
                Date = date,
                IsCurrentMonth = date.Month == month,
                Holiday = HolidayCalendar.Find(date),
                IsToday = date.Date == TaiwanTime.Today,
                Availability = resolve(userId, date)
            });
        }

        return model;
    }

    /// <summary>計算團隊在指定日期的各狀態人數，依日期排序；不含活動資訊。</summary>
    public async Task<List<TeamCalendarDayViewModel>> GetTeamDaysAsync(long teamId, IReadOnlyCollection<DateTime> dates)
    {
        if (dates.Count == 0) return [];

        var userIds = await context.TeamMembers.Where(m => m.TeamId == teamId).Select(m => m.UserId).ToListAsync();
        var resolve = await LoadResolverAsync(userIds, dates.Min().Date, dates.Max().Date);
        return dates.Select(d => d.Date).Distinct().Order().Select(d => CountMembers(userIds, resolve, d)).ToList();
    }

    private static TeamCalendarDayViewModel CountMembers(List<string> userIds, Func<string, DateTime, DayAvailability> resolve, DateTime date)
    {
        var days = userIds.Select(id => resolve(id, date)).ToList();
        return new TeamCalendarDayViewModel
        {
            Date = date,
            AvailableCount = days.Count(d => d.Status == AvailabilityStatus.Available),
            BusyCount = days.Count(d => d.Status == AvailabilityStatus.Busy),
            MaybeCount = days.Count(d => d.Status == AvailabilityStatus.Maybe),
            UnsetCount = days.Count(d => d.Status == null),
            PartlyBusyCount = days.Count(d => d.IsPartlyBusy),
            TotalMemberCount = userIds.Count
        };
    }

    public async Task<TeamCalendarMonthViewModel> GetTeamCalendarMonthAsync(long teamId, int year, int month, string? currentUserId = null)
    {
        var team = await context.Teams
            .Include(t => t.Members)
            .FirstOrDefaultAsync(t => t.TeamId == teamId)
            ?? throw new InvalidOperationException($"Team {teamId} not found.");

        var memberUserIds = team.Members.Select(m => m.UserId).ToList();
        int totalMemberCount = memberUserIds.Count;

        var firstDayOfMonth = new DateTime(year, month, 1);
        var lastDayOfMonth = firstDayOfMonth.AddMonths(1).AddDays(-1);

        int previousDays = (int)firstDayOfMonth.DayOfWeek;
        var calendarStart = firstDayOfMonth.AddDays(-previousDays);

        int nextDays = 6 - (int)lastDayOfMonth.DayOfWeek;
        var calendarEnd = lastDayOfMonth.AddDays(nextDays);

        var resolve = await LoadResolverAsync(memberUserIds, calendarStart, calendarEnd);

        // Candidate dates for OPEN team activities
        var candidateDates = await context.ActivityCandidateDates
            .Include(c => c.Activity)
            .Where(c => c.Activity != null &&
                        c.Activity.TeamId == teamId &&
                        c.Activity.Status == ActivityStatus.Open &&
                        c.CandidateDate >= calendarStart &&
                        c.CandidateDate <= calendarEnd)
            .ToListAsync();

        // Confirmed team activities on final date
        var confirmedTeamActivities = await context.TeamActivities
            .Where(a => a.TeamId == teamId &&
                        a.Status == ActivityStatus.Confirmed &&
                        a.FinalDate.HasValue &&
                        a.FinalDate.Value >= calendarStart &&
                        a.FinalDate.Value <= calendarEnd)
            .ToListAsync();

        var model = new TeamCalendarMonthViewModel
        {
            TeamId = teamId,
            TeamName = team.TeamName,
            Year = year,
            Month = month,
            TotalMembersCount = totalMemberCount
        };

        for (var date = calendarStart.Date; date <= calendarEnd.Date; date = date.AddDays(1))
        {
            var confirmedAct = confirmedTeamActivities.FirstOrDefault(a => a.FinalDate?.Date == date);
            var dayCandidate = candidateDates.FirstOrDefault(c => c.CandidateDate.Date == date);

            var dayModel = CountMembers(memberUserIds, resolve, date);
            dayModel.IsCurrentMonth = date.Month == month;
            dayModel.Holiday = HolidayCalendar.Find(date);
            dayModel.IsToday = date.Date == TaiwanTime.Today;
            dayModel.MyStatus = memberUserIds.Contains(currentUserId ?? "") ? resolve(currentUserId!, date).Status : null;
            dayModel.IsConfirmedDate = confirmedAct != null;
            dayModel.IsCandidateDate = confirmedAct == null && dayCandidate != null;
            dayModel.ActivityId = confirmedAct?.ActivityId ?? dayCandidate?.ActivityId;
            dayModel.ActivityTitle = confirmedAct?.Title ?? dayCandidate?.Activity?.Title;
            dayModel.ActivityTimeText = confirmedAct != null
                ? ScheduleTimeFormatter.Format(confirmedAct.FinalStartTime, confirmedAct.FinalEndTime)
                : ScheduleTimeFormatter.Format(dayCandidate?.StartTime, dayCandidate?.EndTime);

            model.Days.Add(dayModel);
        }

        return model;
    }

    public async Task SetDateOverrideAsync(string userId, DateTime date, AvailabilityStatus? status, string? note = null)
    {
        if (date == default) throw new ArgumentException("Date is required.", nameof(date));
        if (status.HasValue && !Enum.IsDefined(status.Value)) throw new ArgumentOutOfRangeException(nameof(status));
        if (note?.Length > 500) throw new ArgumentException("Note cannot exceed 500 characters.", nameof(note));

        var dateOnly = date.Date;
        var nextDate = dateOnly.AddDays(1);
        var existing = await context.UserDateOverrides
            .FirstOrDefaultAsync(o => o.UserId == userId && o.TargetDate >= dateOnly && o.TargetDate < nextDate);

        if (status == null)
        {
            if (existing != null)
            {
                context.UserDateOverrides.Remove(existing);
            }
        }
        else
        {
            if (existing == null)
            {
                context.UserDateOverrides.Add(new UserDateOverride
                {
                    UserId = userId,
                    TargetDate = dateOnly,
                    AvailabilityStatus = status.Value,
                    Note = note,
                    UpdatedAt = DateTime.UtcNow
                });
            }
            else
            {
                existing.AvailabilityStatus = status.Value;
                existing.Note = note;
                existing.UpdatedAt = DateTime.UtcNow;
            }
        }

        await context.SaveChangesAsync();
    }

    public async Task SaveWeeklyAvailabilityAsync(string userId, Dictionary<int, AvailabilityStatus> weeklySettings, AvailabilityStatus? holidayStatus)
    {
        ArgumentNullException.ThrowIfNull(weeklySettings);
        if (weeklySettings.Count != 7 ||
            weeklySettings.Keys.Any(day => day is < 0 or > 6) ||
            weeklySettings.Values.Any(status => !Enum.IsDefined(status)))
        {
            throw new ArgumentException("Weekly settings must contain valid values for all seven days.", nameof(weeklySettings));
        }

        if (holidayStatus.HasValue && !Enum.IsDefined(holidayStatus.Value)) throw new ArgumentOutOfRangeException(nameof(holidayStatus));

        var user = await context.Users.SingleAsync(u => u.Id == userId);
        user.HolidayAvailabilityStatus = holidayStatus;

        var existingSettings = await context.UserWeeklyAvailabilities
            .Where(w => w.UserId == userId)
            .ToDictionaryAsync(w => w.DayOfWeek);

        foreach (var (dayOfWeek, status) in weeklySettings)
        {
            if (existingSettings.TryGetValue(dayOfWeek, out var setting))
            {
                setting.AvailabilityStatus = status;
                setting.UpdatedAt = DateTime.UtcNow;
            }
            else
            {
                context.UserWeeklyAvailabilities.Add(new UserWeeklyAvailability
                {
                    UserId = userId,
                    DayOfWeek = dayOfWeek,
                    AvailabilityStatus = status,
                    UpdatedAt = DateTime.UtcNow
                });
            }
        }

        await context.SaveChangesAsync();
    }
}
