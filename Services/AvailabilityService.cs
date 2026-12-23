using Microsoft.EntityFrameworkCore;
using TeamSchedule.Data;
using TeamSchedule.Models;
using TeamSchedule.ViewModels;

namespace TeamSchedule.Services;

public class AvailabilityService(ApplicationDbContext context) : IAvailabilityService
{
    public async Task<AvailabilityStatus?> GetFinalStatusAsync(string userId, DateTime date)
    {
        var statuses = await GetFinalStatusesAsync(userId, [date]);
        return statuses[date.Date];
    }

    public async Task<Dictionary<DateTime, AvailabilityStatus?>> GetFinalStatusesAsync(string userId, IReadOnlyCollection<DateTime> dates)
    {
        var result = new Dictionary<DateTime, AvailabilityStatus?>();
        if (dates.Count == 0) return result;

        var start = dates.Min().Date;
        var end = dates.Max().Date.AddDays(1);

        var confirmedDates = (await context.ActivityParticipants
            .Where(p => p.UserId == userId &&
                        p.ParticipationStatus == ParticipationStatus.Joined &&
                        p.Activity!.Status == ActivityStatus.Confirmed &&
                        p.Activity.FinalDate >= start &&
                        p.Activity.FinalDate < end)
            .Select(p => p.Activity!.FinalDate!.Value)
            .ToListAsync())
            .Select(d => d.Date)
            .ToHashSet();

        var overrides = await context.UserDateOverrides
            .Where(o => o.UserId == userId && o.TargetDate >= start && o.TargetDate < end)
            .ToDictionaryAsync(o => o.TargetDate.Date, o => o.AvailabilityStatus);

        var holidayStatus = await GetHolidayAvailabilityAsync(userId);
        var weekly = await GetWeeklyAvailabilityAsync(userId);

        foreach (var date in dates.Select(d => d.Date).Distinct())
        {
            AvailabilityStatus? status = null;
            if (confirmedDates.Contains(date)) status = AvailabilityStatus.Busy;
            else if (overrides.TryGetValue(date, out var overrideStatus)) status = overrideStatus;
            else if (holidayStatus != null && IsDayOff(date)) status = holidayStatus;
            else if (weekly.TryGetValue((int)date.DayOfWeek, out var weeklyStatus)) status = weeklyStatus;

            result[date] = status;
        }

        return result;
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

        // Batch query weekly availabilities
        var weeklyMap = await context.UserWeeklyAvailabilities
            .Where(w => w.UserId == userId)
            .ToDictionaryAsync(w => w.DayOfWeek, w => w.AvailabilityStatus);

        var holidayStatus = await GetHolidayAvailabilityAsync(userId);

        // Batch query date overrides
        var overridesMap = await context.UserDateOverrides
            .Where(o => o.UserId == userId && o.TargetDate >= calendarStart && o.TargetDate <= calendarEnd)
            .ToDictionaryAsync(o => o.TargetDate.Date);

        // Batch query confirmed activities
        var confirmedActivityRows = await context.ActivityParticipants
            .Where(p => p.UserId == userId &&
                        p.ParticipationStatus == ParticipationStatus.Joined &&
                        p.Activity != null &&
                        p.Activity.Status == ActivityStatus.Confirmed &&
                        p.Activity.FinalDate.HasValue &&
                        p.Activity.FinalDate.Value >= calendarStart &&
                        p.Activity.FinalDate.Value <= calendarEnd)
            .Select(p => new
            {
                FinalDate = p.Activity!.FinalDate!.Value,
                p.Activity.FinalStartTime,
                p.Activity.Title
            })
            .ToListAsync();

        // A user may have several confirmed activities on the same date
        var confirmedActivities = confirmedActivityRows
            .GroupBy(a => a.FinalDate.Date)
            .ToDictionary(
                g => g.Key,
                g => string.Join("、", g.OrderBy(a => a.FinalStartTime).Select(a => a.Title)));

        var model = new CalendarMonthViewModel
        {
            Year = year,
            Month = month
        };

        for (var date = calendarStart.Date; date <= calendarEnd.Date; date = date.AddDays(1))
        {
            var dayModel = new CalendarDayViewModel
            {
                Date = date,
                IsCurrentMonth = date.Month == month,
                Holiday = HolidayCalendar.Find(date),
                IsToday = date.Date == DateTime.Today
            };

            if (confirmedActivities.TryGetValue(date, out var activityTitle))
            {
                dayModel.Status = AvailabilityStatus.Busy;
                dayModel.IsConfirmedActivityBusy = true;
                dayModel.ConfirmedActivityTitle = activityTitle;
            }
            else if (overridesMap.TryGetValue(date, out var dateOverride))
            {
                dayModel.Status = dateOverride.AvailabilityStatus;
                dayModel.Note = dateOverride.Note;
            }
            else if (holidayStatus != null && IsDayOff(date))
            {
                dayModel.Status = holidayStatus;
            }
            else if (weeklyMap.TryGetValue((int)date.DayOfWeek, out var weeklyStatus))
            {
                dayModel.Status = weeklyStatus;
            }
            else
            {
                dayModel.Status = null;
            }

            model.Days.Add(dayModel);
        }

        return model;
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

        // Weekly availabilities for all members
        var weeklyAvailabilities = await context.UserWeeklyAvailabilities
            .Where(w => memberUserIds.Contains(w.UserId))
            .ToListAsync();

        // Holiday defaults for members who set one
        var holidayStatuses = await context.Users
            .Where(u => memberUserIds.Contains(u.Id) && u.HolidayAvailabilityStatus != null)
            .ToDictionaryAsync(u => u.Id, u => u.HolidayAvailabilityStatus);

        // Date overrides for all members in date range
        var dateOverrides = await context.UserDateOverrides
            .Where(o => memberUserIds.Contains(o.UserId) && o.TargetDate >= calendarStart && o.TargetDate <= calendarEnd)
            .ToListAsync();

        // Confirmed activities for all members in date range
        var confirmedActivities = await context.ActivityParticipants
            .Include(p => p.Activity)
            .Where(p => memberUserIds.Contains(p.UserId) &&
                        p.ParticipationStatus == ParticipationStatus.Joined &&
                        p.Activity != null &&
                        p.Activity.Status == ActivityStatus.Confirmed &&
                        p.Activity.FinalDate.HasValue &&
                        p.Activity.FinalDate.Value >= calendarStart &&
                        p.Activity.FinalDate.Value <= calendarEnd)
            .ToListAsync();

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
            int dayOfWeek = (int)date.DayOfWeek;
            bool isDayOff = IsDayOff(date);

            int availableCount = 0;
            int busyCount = 0;
            int maybeCount = 0;
            int unsetCount = 0;

            AvailabilityStatus? currentUserStatusOnDate = null;

            foreach (var userId in memberUserIds)
            {
                AvailabilityStatus? userStatus = null;

                // Rule 1: Confirmed activity
                var hasConfirmed = confirmedActivities.Any(p => p.UserId == userId && p.Activity?.FinalDate?.Date == date);
                if (hasConfirmed)
                {
                    userStatus = AvailabilityStatus.Busy;
                }
                else
                {
                    // Rule 2: Override
                    var userOverride = dateOverrides.FirstOrDefault(o => o.UserId == userId && o.TargetDate.Date == date);
                    if (userOverride != null)
                    {
                        userStatus = userOverride.AvailabilityStatus;
                    }
                    else if (isDayOff && holidayStatuses.TryGetValue(userId, out var holidayStatus))
                    {
                        // Rule 3: Holiday
                        userStatus = holidayStatus;
                    }
                    else
                    {
                        // Rule 4: Weekly
                        var userWeekly = weeklyAvailabilities.FirstOrDefault(w => w.UserId == userId && w.DayOfWeek == dayOfWeek);
                        if (userWeekly != null)
                        {
                            userStatus = userWeekly.AvailabilityStatus;
                        }
                    }
                }

                if (currentUserId != null && userId == currentUserId)
                {
                    currentUserStatusOnDate = userStatus;
                }

                switch (userStatus)
                {
                    case AvailabilityStatus.Available:
                        availableCount++;
                        break;
                    case AvailabilityStatus.Busy:
                        busyCount++;
                        break;
                    case AvailabilityStatus.Maybe:
                        maybeCount++;
                        break;
                    default:
                        unsetCount++;
                        break;
                }
            }

            var confirmedAct = confirmedTeamActivities.FirstOrDefault(a => a.FinalDate?.Date == date);
            var dayCandidate = candidateDates.FirstOrDefault(c => c.CandidateDate.Date == date);

            var dayModel = new TeamCalendarDayViewModel
            {
                Date = date,
                IsCurrentMonth = date.Month == month,
                Holiday = HolidayCalendar.Find(date),
                IsToday = date.Date == DateTime.Today,
                AvailableCount = availableCount,
                BusyCount = busyCount,
                MaybeCount = maybeCount,
                UnsetCount = unsetCount,
                TotalMemberCount = totalMemberCount,
                MyStatus = currentUserStatusOnDate,
                IsConfirmedDate = confirmedAct != null,
                IsCandidateDate = confirmedAct == null && dayCandidate != null,
                ActivityId = confirmedAct?.ActivityId ?? dayCandidate?.ActivityId,
                ActivityTitle = confirmedAct?.Title ?? dayCandidate?.Activity?.Title,
                ActivityTimeText = confirmedAct != null
                    ? ScheduleTimeFormatter.Format(confirmedAct.FinalStartTime, confirmedAct.FinalEndTime)
                    : ScheduleTimeFormatter.Format(dayCandidate?.StartTime, dayCandidate?.EndTime)
            };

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
