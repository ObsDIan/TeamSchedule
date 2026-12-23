namespace TeamSchedule.Services;

/// <summary>
/// 某日的時段。沒有開始時間代表整天；結束時間早於開始時間代表結束於隔日。
/// </summary>
public record TimeSlot(DateTime Date, TimeSpan? Start, TimeSpan? End)
{
    /// <summary>只填開始時間時採用的長度，月曆、投票預選與 ICS 匯出共用。</summary>
    public static readonly TimeSpan DefaultDuration = TimeSpan.FromHours(1);

    /// <summary>跨午夜時段的長度上限，用來擋下起訖時間填反的輸入（例如 15:00~14:00）。</summary>
    public const int MaxOvernightHours = 16;

    public bool IsAllDay => Start == null;
    public bool IsOvernight => End < Start;

    public DateTime StartAt => Date.Date + (Start ?? TimeSpan.Zero);

    public DateTime EndAt =>
        IsAllDay ? Date.Date.AddDays(1)
        : End == null ? StartAt + DefaultDuration
        : Date.Date + End.Value + (IsOvernight ? TimeSpan.FromDays(1) : TimeSpan.Zero);

    /// <summary>首尾相接（例如 14:00 結束、14:00 開始）不算重疊。</summary>
    public bool Overlaps(TimeSlot other) => StartAt < other.EndAt && other.StartAt < EndAt;
}
