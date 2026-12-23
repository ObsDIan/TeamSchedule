using TeamSchedule.ViewModels;

namespace TeamSchedule.Services;

/// <summary>權限不足時拋出 UnauthorizedAccessException，操作無效時拋出 InvalidOperationException。</summary>
public interface ITeamSettingsService
{
    Task<TeamSettingsViewModel> GetSettingsAsync(string userId, long teamId);
    Task UpdateTeamAsync(string ownerUserId, long teamId, string teamName, string? description);
    Task ResetInviteCodeAsync(string ownerUserId, long teamId);
    Task RemoveMemberAsync(string ownerUserId, long teamId, string memberUserId);
    Task LeaveTeamAsync(string userId, long teamId);
    Task TransferTeamAsync(string ownerUserId, long teamId, string newOwnerUserId);
    Task DeleteTeamAsync(string ownerUserId, long teamId);
}
