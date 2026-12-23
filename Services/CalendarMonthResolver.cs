namespace TeamSchedule.Services;

public static class CalendarMonthResolver
{
    public const int MinYear = 2000;
    public const int MaxYear = 2100;

    /// <summary>
    /// 未指定的年或月以今天補上；若結果超出可顯示範圍，則回到本月。
    /// </summary>
    public static (int Year, int Month) Resolve(int? year, int? month, DateTime today)
    {
        int targetYear = year ?? today.Year;
        int targetMonth = month ?? today.Month;

        return targetYear is >= MinYear and <= MaxYear && targetMonth is >= 1 and <= 12
            ? (targetYear, targetMonth)
            : (today.Year, today.Month);
    }
}
