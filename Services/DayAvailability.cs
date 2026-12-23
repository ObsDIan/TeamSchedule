using TeamSchedule.Models;
using TeamSchedule.ViewModels;

namespace TeamSchedule.Services;

/// <summary>已確認參加的活動所占用的時段；沒有開始時間代表整天。</summary>
public record BusySlot(string Title, TimeSpan? Start, TimeSpan? End)
{
    /// <summary>只填開始時間時採用的長度，與 ICS 匯出一致。</summary>
    public static readonly TimeSpan DefaultDuration = TimeSpan.FromHours(1);

    public bool IsAllDay => Start == null;
    public string TimeText => IsAllDay ? "整天" : ScheduleTimeFormatter.Format(Start, End);

    /// <summary>首尾相接（例如 14:00 結束、14:00 開始）不算重疊。</summary>
    public bool Overlaps(TimeSpan? start, TimeSpan? end)
    {
        if (Start is not { } mine || start is not { } other) return true;

        return mine < (end ?? other + DefaultDuration) && other < (End ?? mine + DefaultDuration);
    }
}

/// <param name="BaseStatus">不考慮活動時的狀態：單日設定、國定假日預設、每週預設；皆無則為 null。</param>
/// <param name="Note">單日設定的備註。</param>
/// <param name="Activities">當天已確認參加的活動，依開始時間排序。</param>
public record DayAvailability(AvailabilityStatus? BaseStatus, string? Note, IReadOnlyList<BusySlot> Activities)
{
    public bool HasAllDayActivity => Activities.Any(a => a.IsAllDay);

    /// <summary>整天的狀態；有時段的活動不會讓整天變成忙碌。</summary>
    public AvailabilityStatus? Status => HasAllDayActivity ? AvailabilityStatus.Busy : BaseStatus;

    public bool IsPartlyBusy => Activities.Count > 0 && Status != AvailabilityStatus.Busy;

    /// <summary>指定時段的狀態；沒有開始時間代表詢問整天。</summary>
    public AvailabilityStatus? StatusFor(TimeSpan? start, TimeSpan? end) =>
        Activities.Any(a => a.Overlaps(start, end)) ? AvailabilityStatus.Busy : BaseStatus;
}
