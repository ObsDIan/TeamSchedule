using TeamSchedule.Models;

namespace TeamSchedule.Services;

public interface INotificationService
{
    /// <summary>SMTP 設定是否完整；不代表郵件伺服器一定能連線。</summary>
    bool IsEmailConfigured { get; }

    /// <summary>寄送重設密碼連結，只寄給帳號本人。</summary>
    Task SendPasswordResetAsync(ApplicationUser user, string token);

    /// <summary>寄送註冊驗證連結。</summary>
    Task SendEmailConfirmationAsync(ApplicationUser user, string token);

    /// <summary>寄送變更 Email 的驗證連結，寄到新的 Email。</summary>
    Task SendEmailChangeAsync(ApplicationUser user, string newEmail, string token);

    /// <summary>通知成員有新活動可以投票；activity 需包含團隊與候選時段。</summary>
    Task SendActivityCreatedAsync(TeamActivity activity, string creatorName, IReadOnlyList<ApplicationUser> recipients);

    /// <summary>提醒尚未完成投票的成員；傳回是否成功交給郵件伺服器。</summary>
    Task<bool> SendVoteReminderAsync(TeamActivity activity, IReadOnlyList<ApplicationUser> recipients);

    Task SendActivityConfirmedAsync(TeamActivity activity, IReadOnlyList<ApplicationUser> recipients);
    Task SendActivityCancelledAsync(TeamActivity activity, IReadOnlyList<ApplicationUser> recipients);
}
