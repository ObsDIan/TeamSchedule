using TeamSchedule.ViewModels;

namespace TeamSchedule.Services;

/// <summary>權限不足時拋出 UnauthorizedAccessException，操作無效時拋出 InvalidOperationException。</summary>
public interface ITeamSettingsService
{
    Task<TeamSettingsViewModel> GetSettingsAsync(string userId, long teamId);
    Task UpdateTeamAsync(string userId, long teamId, string teamName, string? description);
    Task ResetInviteCodeAsync(string userId, long teamId);
    Task RemoveMemberAsync(string userId, long teamId, string memberUserId);
    Task SetAdminAsync(string ownerUserId, long teamId, string memberUserId, bool isAdmin);
    Task LeaveTeamAsync(string userId, long teamId);
    Task TransferTeamAsync(string ownerUserId, long teamId, string newOwnerUserId);
    Task DeleteTeamAsync(string ownerUserId, long teamId);
}
