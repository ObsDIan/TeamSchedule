using System.Text.Json;

namespace TeamSchedule.Services;

/// <param name="IsDayOff">true 為放假日，false 為補行上班日。</param>
public record Holiday(string Name, bool IsDayOff);

/// <summary>
/// 臺灣國定假日，資料來自行政院人事行政總處「政府行政機關辦公日曆表」。
/// 用於月曆標示，以及套用使用者的國定假日預設；新增年度時更新 Data/taiwan-holidays.json。
/// </summary>
public static class HolidayCalendar
{
    private static readonly IReadOnlyDictionary<DateOnly, Holiday> Holidays = Load();

    public static Holiday? Find(DateTime date) => Holidays.GetValueOrDefault(DateOnly.FromDateTime(date));

    private static Dictionary<DateOnly, Holiday> Load()
    {
        using var stream = typeof(HolidayCalendar).Assembly.GetManifestResourceStream("taiwan-holidays.json")
            ?? throw new InvalidOperationException("找不到國定假日資料。");
        return JsonSerializer.Deserialize<Dictionary<DateOnly, Holiday>>(stream, JsonSerializerOptions.Web)!;
    }
}
