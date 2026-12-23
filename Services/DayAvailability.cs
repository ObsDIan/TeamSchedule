using TeamSchedule.Models;

namespace TeamSchedule.Services;

/// <summary>已確認參加的活動所占用的時段。</summary>
public record BusySlot(string Title, DateTime Date, TimeSpan? Start, TimeSpan? End) : TimeSlot(Date, Start, End)
{
    /// <summary>從指定日期來看的時間文字，不在當天的時間會標示前日或隔日。</summary>
    public string TimeTextOn(DateTime date)
    {
        if (IsAllDay) return DayPrefix(StartAt, date) + "整天";

        var text = Label(StartAt, date);
        return End == null ? text : $"{text}~{Label(EndAt, date)}";
    }

    private static string Label(DateTime time, DateTime date) => $"{DayPrefix(time, date)}{time:HH:mm}";

    private static string DayPrefix(DateTime time, DateTime date) =>
        time.Date < date.Date ? "前日" : time.Date > date.Date ? "隔日" : "";
}

/// <param name="BaseStatus">不考慮活動時的狀態：單日設定、國定假日預設、每週預設；皆無則為 null。</param>
/// <param name="Note">單日設定的備註。</param>
/// <param name="Activities">占用到當天的已參加活動，包含前一天跨午夜的活動，依開始時間排序。</param>
public record DayAvailability(AvailabilityStatus? BaseStatus, string? Note, IReadOnlyList<BusySlot> Activities)
{
    public bool HasAllDayActivity => Activities.Any(a => a.IsAllDay);

    /// <summary>整天的狀態；有時段的活動不會讓整天變成忙碌。</summary>
    public AvailabilityStatus? Status => HasAllDayActivity ? AvailabilityStatus.Busy : BaseStatus;

    public bool IsPartlyBusy => Activities.Count > 0 && Status != AvailabilityStatus.Busy;
}
