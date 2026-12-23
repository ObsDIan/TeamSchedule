using TeamSchedule.ViewModels;

namespace TeamSchedule.Services;

public interface IAccountDeletionService
{
    Task<AccountDeletionBlockers> GetBlockersAsync(string userId);
    Task TransferTeamAsync(string ownerUserId, long teamId, string newOwnerUserId);
    Task DeleteTeamAsync(string ownerUserId, long teamId);
    Task TransferCreatedActivitiesAsync(string userId);

    /// <summary>刪除帳號與個人紀錄；仍有未處理的團隊或活動時不做任何變更並回傳 false。</summary>
    Task<bool> DeleteAccountAsync(string userId);
}
