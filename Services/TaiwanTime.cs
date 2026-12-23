namespace TeamSchedule.Services;

/// <summary>
/// 台灣目前的日期。判斷「今天」時一律使用這裡，不使用 DateTime.Today，避免結果隨主機時區改變。
/// </summary>
public static class TaiwanTime
{
    // 台灣沒有日光節約時間，固定為 UTC+8，不需依賴主機的時區資料
    private static readonly TimeSpan Offset = TimeSpan.FromHours(8);

    public static DateTime Today => DateOf(DateTimeOffset.UtcNow);

    /// <summary>將資料庫中的 UTC 時間轉為台灣時間，供畫面顯示。</summary>
    public static DateTime FromUtc(DateTime utc) => utc + Offset;

    public static DateTime DateOf(DateTimeOffset time) => time.ToOffset(Offset).Date;
}
