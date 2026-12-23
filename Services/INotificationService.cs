using TeamSchedule.Models;

namespace TeamSchedule.Services;

public interface INotificationService
{
    /// <summary>SMTP 設定是否完整；不代表郵件伺服器一定能連線。</summary>
    bool IsEmailConfigured { get; }

    /// <summary>寄送重設密碼連結，只寄給帳號本人。</summary>
    Task SendPasswordResetAsync(ApplicationUser user, string token);

    Task SendActivityConfirmedAsync(TeamActivity activity, IReadOnlyList<ApplicationUser> recipients);
    Task SendActivityCancelledAsync(TeamActivity activity, IReadOnlyList<ApplicationUser> recipients);
}
