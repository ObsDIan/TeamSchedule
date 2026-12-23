using TeamSchedule.Models;
using TeamSchedule.ViewModels;

namespace TeamSchedule.Services;

public interface ITeamService
{
    Task<long> CreateTeamAsync(string userId, string teamName, string? description);
    Task<bool> JoinTeamByInviteCodeAsync(string userId, string inviteCode);
    Task<TeamListViewModel> GetUserTeamsAsync(string userId);
    Task<string> GetTeamNameForMemberAsync(long teamId, string userId);
    Task<TeamDetailViewModel> GetTeamDetailAsync(long teamId, string userId, int? year, int? month);
    Task<long> CreateActivityAsync(string userId, long teamId, string title, string? description, List<ActivityCandidateDateInput> candidateDates);
    Task<EditActivityViewModel> GetActivityForEditAsync(string userId, long activityId);

    /// <summary>更新活動名稱與說明；投票中或已定案的活動都可修改，不影響投票。</summary>
    Task UpdateActivityAsync(string userId, long activityId, string title, string? description);
    Task<EditCandidatesViewModel> GetCandidatesForEditAsync(string userId, long activityId);

    /// <summary>更新候選時段；未變動的時段保留投票，移除或修改的時段會清除投票。</summary>
    Task<(int Added, int Removed)> UpdateCandidatesAsync(string userId, long activityId, List<ActivityCandidateDateInput> candidateDates);
    Task<ActivityDetailViewModel> GetActivityDetailAsync(long activityId, string userId);
    Task<TeamActivity> GetActivityForExportAsync(long activityId, string userId);
    Task RespondActivityAsync(string userId, long activityId, long candidateDateId, ActivityResponseStatus responseStatus);

    /// <summary>一次送出多個候選日期的投票；已投過的日期保留原本的選擇。回傳新增的票數。</summary>
    Task<int> RespondUnansweredAsync(string userId, long activityId, IReadOnlyDictionary<long, ActivityResponseStatus> responses);

    /// <summary>寄信提醒其他尚未完成投票的成員，傳回提醒人數。</summary>
    Task<int> RemindVotersAsync(string userId, long activityId);
    Task ConfirmActivityAsync(string userId, long activityId, long candidateDateId);
    Task CancelActivityAsync(string userId, long activityId);
}
