using System.ComponentModel.DataAnnotations;
using TeamSchedule.Models;
using TeamSchedule.Services;

namespace TeamSchedule.ViewModels;

public static class ScheduleTimeFormatter
{
    /// <summary>顯示用，跨午夜的結束時間會標示隔日。</summary>
    public static string Format(TimeSpan? start, TimeSpan? end) => Format(start, end, end < start ? "隔日" : "");

    /// <summary>輸入格式，可直接貼回候選日期欄位。</summary>
    public static string FormatInput(TimeSpan? start, TimeSpan? end) => Format(start, end, "");

    private static string Format(TimeSpan? start, TimeSpan? end, string endPrefix)
    {
        if (!start.HasValue) return string.Empty;
        return end.HasValue
            ? $"{start.Value.ToString(@"hh\:mm")}~{endPrefix}{end.Value.ToString(@"hh\:mm")}"
            : start.Value.ToString(@"hh\:mm");
    }
}

public record ActivityCandidateDateInput
{
    public DateTime Date { get; init; }
    public TimeSpan? StartTime { get; init; }
    public TimeSpan? EndTime { get; init; }
}

public class TeamListViewModel
{
    public List<TeamItemViewModel> MyTeams { get; set; } = new();
}

public class TeamItemViewModel
{
    public long TeamId { get; set; }
    public string TeamName { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string InviteCode { get; set; } = string.Empty;
    public TeamRole MyRole { get; set; }
    public int MemberCount { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class CreateTeamViewModel
{
    [Required(ErrorMessage = "請輸入團隊名稱")]
    [StringLength(100, ErrorMessage = "團隊名稱長度不能超過 100 個字")]
    public string TeamName { get; set; } = string.Empty;

    [StringLength(500, ErrorMessage = "說明長度不能超過 500 個字")]
    public string? Description { get; set; }
}

public class TeamSettingsViewModel
{
    public long TeamId { get; set; }
    public string TeamName { get; set; } = string.Empty;
    public string InviteCode { get; set; } = string.Empty;
    public TeamRole MyRole { get; set; }
    public bool IsOwner => MyRole == TeamRole.Owner;
    public bool CanManage => MyRole is TeamRole.Owner or TeamRole.Admin;
    public CreateTeamViewModel Input { get; set; } = new();
    public List<TeamMemberItemViewModel> OtherMembers { get; set; } = new();
}

public class JoinTeamViewModel
{
    [Required(ErrorMessage = "請輸入團隊邀請碼")]
    [StringLength(50, ErrorMessage = "邀請碼格式不正確")]
    public string InviteCode { get; set; } = string.Empty;
}

public class TeamDetailViewModel
{
    public long TeamId { get; set; }
    public string TeamName { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string InviteCode { get; set; } = string.Empty;
    public TeamRole MyRole { get; set; }
    public List<TeamMemberItemViewModel> Members { get; set; } = new();
    public TeamCalendarMonthViewModel Calendar { get; set; } = new();
    public List<ActivitySummaryViewModel> OngoingActivities { get; set; } = new();
    public List<ActivitySummaryViewModel> ConfirmedActivities { get; set; } = new();
}

public class TeamMemberItemViewModel
{
    public string UserId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public TeamRole Role { get; set; }
    public DateTime JoinedAt { get; set; }
}

public class CreateActivityViewModel
{
    public long TeamId { get; set; }
    public string TeamName { get; set; } = string.Empty;

    [Required(ErrorMessage = "請輸入活動名稱")]
    [StringLength(200, ErrorMessage = "名稱長度不能超過 200 字")]
    public string Title { get; set; } = string.Empty;

    [StringLength(1000, ErrorMessage = "說明長度不能超過 1000 字")]
    public string? Description { get; set; }

    [Required(ErrorMessage = "請至少選擇一個候選日期")]
    public string CandidateDatesInput { get; set; } = string.Empty; // 逗號分隔或日期字串
}

public class EditActivityViewModel
{
    public long ActivityId { get; set; }

    [Required(ErrorMessage = "請輸入活動名稱")]
    [StringLength(200, ErrorMessage = "名稱長度不能超過 200 字")]
    public string Title { get; set; } = string.Empty;

    [StringLength(1000, ErrorMessage = "說明長度不能超過 1000 字")]
    public string? Description { get; set; }
}

public class EditCandidatesViewModel
{
    public long ActivityId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string CandidateDatesInput { get; set; } = string.Empty;
    public List<(string Candidate, int Votes)> VotedCandidates { get; set; } = new();
}

public class ActivitySummaryViewModel
{
    public long ActivityId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public ActivityStatus Status { get; set; }
    public DateTime? FinalDate { get; set; }
    public TimeSpan? FinalStartTime { get; set; }
    public TimeSpan? FinalEndTime { get; set; }
    public string FinalTimeRangeText => ScheduleTimeFormatter.Format(FinalStartTime, FinalEndTime);
    public int CandidateDatesCount { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class ActivityDetailViewModel
{
    public long ActivityId { get; set; }
    public long TeamId { get; set; }
    public string TeamName { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public ActivityStatus Status { get; set; }
    public DateTime? FinalDate { get; set; }
    public TimeSpan? FinalStartTime { get; set; }
    public TimeSpan? FinalEndTime { get; set; }
    public string FinalTimeRangeText => ScheduleTimeFormatter.Format(FinalStartTime, FinalEndTime);
    public bool CanManage { get; set; }

    /// <summary>可以寄信提醒的成員名稱；沒有管理權限或無法寄信時為空。</summary>
    public List<string> PendingVoters { get; set; } = [];

    /// <summary>還不能再次提醒時，下次可以提醒的時間（UTC）。</summary>
    public DateTime? NextReminderAt { get; set; }
    public List<CandidateDateItemViewModel> CandidateDates { get; set; } = new();
    public List<ActivityMemberResponseViewModel> MemberResponses { get; set; } = new();
}

public class CandidateDateItemViewModel
{
    public long CandidateDateId { get; set; }
    public DateTime CandidateDate { get; set; }
    public TimeSpan? StartTime { get; set; }
    public TimeSpan? EndTime { get; set; }
    public TimeSlot Slot => new(CandidateDate, StartTime, EndTime);
    public string TimeRangeText => ScheduleTimeFormatter.Format(StartTime, EndTime);
    public int JoinCount { get; set; }
    public int DeclineCount { get; set; }
    public int MaybeCount { get; set; }
    public ActivityResponseStatus? MyResponse { get; set; }

    /// <summary>尚未投票時，依個人狀態推得的建議；沒有設定狀態則為 null。</summary>
    public ActivityResponseStatus? SuggestedResponse { get; set; }

    /// <summary>目前使用者當天已確認參加的活動，以及隔天與此時段重疊的活動；只顯示給本人。</summary>
    public IReadOnlyList<BusySlot> MyActivities { get; set; } = [];
}

public class ActivityMemberResponseViewModel
{
    public string UserId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public Dictionary<long, ActivityResponseStatus> Responses { get; set; } = new();
}

public class RespondActivityRequestModel
{
    public long ActivityId { get; set; }
    public long CandidateDateId { get; set; }
    public ActivityResponseStatus ResponseStatus { get; set; }
}
