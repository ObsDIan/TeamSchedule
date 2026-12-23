using System.Net;
using System.Net.Mail;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using TeamSchedule.Models;
using TeamSchedule.ViewModels;

namespace TeamSchedule.Services;

public class NotificationService(
    IConfiguration configuration,
    ILogger<NotificationService> logger) : INotificationService
{
    private const string ActivityIntro = "您好，您所屬團隊的活動狀態已更新，詳情如下：";

    public bool IsEmailConfigured =>
        !string.IsNullOrWhiteSpace(configuration["Smtp:Host"]) &&
        !string.IsNullOrWhiteSpace(configuration["Smtp:From"]) &&
        configuration.GetValue<int?>("Smtp:Port") > 0;

    public async Task SendPasswordResetAsync(ApplicationUser user, string token)
    {
        var emailBody = BuildEmailHtml(
            title: "🔑 重設密碼",
            intro: "您好，我們收到重設密碼的申請。如果不是您本人申請，請忽略這封信，您的密碼不會變更。",
            detailItems: new Dictionary<string, string>
            {
                ["帳號"] = user.UserName ?? "",
                ["連結有效時間"] = $"{AccountLinks.PasswordResetHours} 小時，使用一次後失效"
            },
            actionText: "設定新密碼",
            url: GetAccountUrl("ResetPassword", user, token));

        await SendEmailAsync("【TeamSchedule】重設密碼", emailBody, [user], useBcc: false);
    }

    public async Task SendEmailConfirmationAsync(ApplicationUser user, string token)
    {
        var emailBody = BuildEmailHtml(
            title: "✉️ 驗證您的 Email",
            intro: "您好，歡迎加入 TeamSchedule！請驗證 Email 以完成註冊。如果不是您本人註冊，請忽略這封信，不要點選連結。",
            detailItems: new Dictionary<string, string>
            {
                ["帳號"] = user.UserName ?? "",
                ["連結有效時間"] = $"{AccountLinks.EmailConfirmationHours} 小時"
            },
            actionText: "驗證 Email",
            url: GetAccountUrl("ConfirmEmail", user, token));

        await SendEmailAsync("【TeamSchedule】驗證您的 Email", emailBody, [user], useBcc: false);
    }

    public async Task SendEmailChangeAsync(ApplicationUser user, string newEmail, string token)
    {
        var emailBody = BuildEmailHtml(
            title: "✉️ 驗證新的 Email",
            intro: "您好，我們收到變更登入 Email 的申請，驗證後才會生效。如果不是您本人申請，請忽略這封信，不要點選連結。",
            detailItems: new Dictionary<string, string>
            {
                ["新的 Email"] = newEmail,
                ["連結有效時間"] = $"{AccountLinks.EmailConfirmationHours} 小時"
            },
            actionText: "確認變更 Email",
            url: GetAccountUrl("ConfirmEmailChange", user, token, newEmail));

        var recipient = new ApplicationUser { Email = newEmail, DisplayName = user.DisplayName };
        await SendEmailAsync("【TeamSchedule】驗證新的 Email", emailBody, [recipient], useBcc: false);
    }

    public async Task SendActivityConfirmedAsync(TeamActivity activity, IReadOnlyList<ApplicationUser> recipients)
    {
        var teamName = activity.Team?.TeamName ?? "";
        var subject = $"【TeamSchedule】活動「{activity.Title}」已定案";
        var emailBody = BuildEmailHtml(
            title: "🎉 活動已定案通知",
            intro: ActivityIntro,
            detailItems: new Dictionary<string, string>
            {
                ["活動名稱"] = activity.Title,
                ["團隊"] = teamName,
                ["定案日期"] = FormatDate(activity),
                ["時間"] = FormatTime(activity)
            },
            actionText: "查看活動詳情",
            url: GetActivityUrl(activity));

        await SendEmailAsync(subject, emailBody, recipients);
    }

    public async Task SendActivityCancelledAsync(TeamActivity activity, IReadOnlyList<ApplicationUser> recipients)
    {
        var teamName = activity.Team?.TeamName ?? "";
        var subject = $"【TeamSchedule】活動「{activity.Title}」已取消";
        var detailItems = new Dictionary<string, string>
        {
            ["活動名稱"] = activity.Title,
            ["團隊"] = teamName,
            ["狀態"] = "已取消"
        };
        // 投票期間取消的活動還沒有定案日期
        if (activity.FinalDate.HasValue)
        {
            detailItems["原定日期"] = FormatDate(activity);
            detailItems["時間"] = FormatTime(activity);
        }
        var emailBody = BuildEmailHtml(
            title: "⚠️ 活動取消通知",
            intro: ActivityIntro,
            detailItems: detailItems,
            actionText: "查看活動詳情",
            url: GetActivityUrl(activity));

        await SendEmailAsync(subject, emailBody, recipients);
    }

    private async Task SendEmailAsync(string subject, string htmlBody, IReadOnlyList<ApplicationUser> recipients, bool useBcc = true)
    {
        if (!IsEmailConfigured)
        {
            logger.LogWarning("SMTP 設定不完整（缺少 Smtp:Host、Smtp:Port 或 Smtp:From），略過 Email 通知。");
            return;
        }

        var emailRecipients = recipients.Where(r => !string.IsNullOrWhiteSpace(r.Email)).ToList();
        if (emailRecipients.Count == 0)
        {
            logger.LogWarning("通知對象均無 Email 資料，略過 Email 通知。");
            return;
        }

        var host = configuration["Smtp:Host"]!;
        var port = configuration.GetValue<int>("Smtp:Port");
        var from = configuration["Smtp:From"]!;
        var userName = configuration["Smtp:UserName"];
        var password = configuration["Smtp:Password"];
        var enableSsl = configuration.GetValue<bool?>("Smtp:EnableSsl") ?? true;

        try
        {
#pragma warning disable SYSLIB0014
            using var smtpClient = new SmtpClient(host, port)
            {
                EnableSsl = enableSsl,
                Timeout = 15000,
                Credentials = string.IsNullOrWhiteSpace(userName) ? null : new NetworkCredential(userName, password)
            };

            using var mailMessage = new MailMessage
            {
                From = new MailAddress(from),
                Subject = subject,
                SubjectEncoding = Encoding.UTF8,
                Body = htmlBody,
                BodyEncoding = Encoding.UTF8,
                IsBodyHtml = true
            };

            // 群體通知的收件人放密件副本，避免彼此的 Email 隨信件外流
            if (useBcc) mailMessage.To.Add(new MailAddress(from));
            var addresses = useBcc ? mailMessage.Bcc : mailMessage.To;
            foreach (var recipient in emailRecipients)
            {
                addresses.Add(new MailAddress(recipient.Email!, recipient.DisplayName));
            }

            await smtpClient.SendMailAsync(mailMessage);
#pragma warning restore SYSLIB0014
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "寄送 Email 通知失敗（Subject：{Subject}）。", subject);
        }
    }

    private static string FormatDate(TeamActivity activity) => activity.FinalDate?.ToString("yyyy-MM-dd (ddd)") ?? "";

    private static string FormatTime(TeamActivity activity) => activity.FinalStartTime.HasValue
        ? ScheduleTimeFormatter.Format(activity.FinalStartTime, activity.FinalEndTime)
        : "整天";

    private string GetSiteUrl() => (configuration["SiteUrl"] ?? "https://teamschedule.local").TrimEnd('/');

    /// <summary>網址只能取自設定；若採用要求的 Host 標頭，攻擊者可讓信中連結指向自己的網站。</summary>
    private string GetAccountUrl(string page, ApplicationUser user, string token, string? newEmail = null)
    {
        var query = new Dictionary<string, string?> { ["userId"] = user.Id, ["code"] = AccountLinks.Encode(token) };
        if (newEmail != null) query["email"] = newEmail;
        return QueryHelpers.AddQueryString($"{GetSiteUrl()}/Identity/Account/{page}", query);
    }

    private string GetActivityUrl(TeamActivity activity) => $"{GetSiteUrl()}/Team/ActivityDetail/{activity.ActivityId}";

    private static string BuildEmailHtml(string title, string intro, Dictionary<string, string> detailItems, string actionText, string url)
    {
        var items = string.Join("", detailItems.Select(kv =>
            $"<li><strong>{WebUtility.HtmlEncode(kv.Key)}：</strong>{WebUtility.HtmlEncode(kv.Value)}</li>"));

        return $"""
            <html>
            <body style="font-family:微軟正黑體, Microsoft JhengHei, sans-serif; color:#212529;">
                <h2 style="color:#0d6efd;">{WebUtility.HtmlEncode(title)}</h2>
                <p>{WebUtility.HtmlEncode(intro)}</p>
                <ul>
                    {items}
                </ul>
                <p><a href="{WebUtility.HtmlEncode(url)}" style="color:#0d6efd;">{WebUtility.HtmlEncode(actionText)}</a></p>
            </body>
            </html>
            """;
    }
}
