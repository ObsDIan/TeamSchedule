using TeamSchedule.Models;
using TeamSchedule.ViewModels;

namespace TeamSchedule.Services;

public interface IAvailabilityService
{
    Task<AvailabilityStatus?> GetFinalStatusAsync(string userId, DateTime date);
    Task<Dictionary<DateTime, DayAvailability>> GetDaysAsync(string userId, IReadOnlyCollection<DateTime> dates);
    Task<Dictionary<int, AvailabilityStatus>> GetWeeklyAvailabilityAsync(string userId);
    Task<AvailabilityStatus?> GetHolidayAvailabilityAsync(string userId);
    Task<CalendarMonthViewModel> GetPersonalCalendarMonthAsync(string userId, int year, int month);
    Task<List<TeamCalendarDayViewModel>> GetTeamDaysAsync(long teamId, IReadOnlyCollection<DateTime> dates);
    Task<TeamCalendarMonthViewModel> GetTeamCalendarMonthAsync(long teamId, int year, int month, string? currentUserId = null);
    Task SetDateOverrideAsync(string userId, DateTime date, AvailabilityStatus? status, string? note = null);
    Task SaveWeeklyAvailabilityAsync(string userId, Dictionary<int, AvailabilityStatus> weeklySettings, AvailabilityStatus? holidayStatus);
}
