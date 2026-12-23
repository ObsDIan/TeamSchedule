using TeamSchedule.Models;

namespace TeamSchedule.ViewModels;

public class HomeDashboardViewModel
{
    public bool IsAuthenticated { get; set; }
    public string? UserName { get; set; }

    // Real Metrics
    public int MyTeamsCount { get; set; }

    /// <summary>只加入一個團隊時的團隊 ID，可直接前往建立活動。</summary>
    public long? OnlyTeamId { get; set; }
    public int OpenActivitiesCount { get; set; }
    public int ConfirmedActivitiesCount { get; set; }

    // Real Recent Activities
    public List<HomeActivityItemViewModel> RecentActivities { get; set; } = new();

    /// <summary>沒有團隊時為 null。</summary>
    public HomePreviewViewModel? Preview { get; set; }
}

/// <summary>團隊有空人數預覽；有活動時為該活動的候選日期，否則為團隊近幾天。</summary>
public class HomePreviewViewModel
{
    public const int MaxDays = 4;

    public long TeamId { get; set; }
    public string TeamName { get; set; } = string.Empty;
    public long? ActivityId { get; set; }
    public string? ActivityTitle { get; set; }

    /// <summary>尚未過期的候選日期總數，可能多於顯示的天數。</summary>
    public int CandidateDayCount { get; set; }
    public List<TeamCalendarDayViewModel> Days { get; set; } = [];

    public bool IsRecommended(TeamCalendarDayViewModel day) =>
        day.AvailableCount > 0 && day.AvailableCount == Days.Max(d => d.AvailableCount);
}

public class HomeActivityItemViewModel
{
    public long ActivityId { get; set; }
    public long TeamId { get; set; }
    public string ActivityTitle { get; set; } = string.Empty;
    public string TeamName { get; set; } = string.Empty;
    public DateTime? DisplayDate { get; set; }
    public ActivityStatus Status { get; set; }
    public int CandidateCount { get; set; }
    public int MyResponseCount { get; set; }

    /// <summary>進行中活動的回覆進度；只回覆部分時段時顯示數量。</summary>
    public string ReplyText =>
        MyResponseCount == 0 ? "等待回覆"
        : MyResponseCount < CandidateCount ? $"已回覆 {MyResponseCount}／{CandidateCount}"
        : "已回覆";
}
