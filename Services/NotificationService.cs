using System.Net;
using System.Net.Mail;
using System.Text;
using TeamSchedule.Models;
using TeamSchedule.ViewModels;

namespace TeamSchedule.Services;

public class NotificationService(
    IConfiguration configuration,
    ILogger<NotificationService> logger) : INotificationService
{
    public async Task SendActivityConfirmedAsync(TeamActivity activity, IReadOnlyList<ApplicationUser> recipients)
    {
        var teamName = activity.Team?.TeamName ?? "";
        var subject = $"【TeamSchedule】活動「{activity.Title}」已定案";
        var emailBody = BuildEmailHtml(
            title: "🎉 活動已定案通知",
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
            detailItems: detailItems,
            actionText: "查看活動詳情",
            url: GetActivityUrl(activity));

        await SendEmailAsync(subject, emailBody, recipients);
    }

    private async Task SendEmailAsync(string subject, string htmlBody, IReadOnlyList<ApplicationUser> recipients)
    {
        var host = configuration["Smtp:Host"];
        var port = configuration.GetValue<int?>("Smtp:Port");
        var from = configuration["Smtp:From"];

        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(from) || port is null or <= 0)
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

        var userName = configuration["Smtp:UserName"];
        var password = configuration["Smtp:Password"];
        var enableSsl = configuration.GetValue<bool?>("Smtp:EnableSsl") ?? true;

        try
        {
#pragma warning disable SYSLIB0014
            using var smtpClient = new SmtpClient(host, port.Value)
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

            // 收件人放密件副本，避免彼此的 Email 隨信件外流
            mailMessage.To.Add(new MailAddress(from));
            foreach (var recipient in emailRecipients)
            {
                mailMessage.Bcc.Add(new MailAddress(recipient.Email!, recipient.DisplayName));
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

    private string GetActivityUrl(TeamActivity activity)
    {
        var siteUrl = configuration["SiteUrl"] ?? "https://teamschedule.local";
        return $"{siteUrl.TrimEnd('/')}/Team/ActivityDetail/{activity.ActivityId}";
    }

    private static string BuildEmailHtml(string title, Dictionary<string, string> detailItems, string actionText, string url)
    {
        var items = string.Join("", detailItems.Select(kv =>
            $"<li><strong>{WebUtility.HtmlEncode(kv.Key)}：</strong>{WebUtility.HtmlEncode(kv.Value)}</li>"));

        return $"""
            <html>
            <body style="font-family:微軟正黑體, Microsoft JhengHei, sans-serif; color:#212529;">
                <h2 style="color:#0d6efd;">{WebUtility.HtmlEncode(title)}</h2>
                <p>您好，您所屬團隊的活動狀態已更新，詳情如下：</p>
                <ul>
                    {items}
                </ul>
                <p><a href="{WebUtility.HtmlEncode(url)}" style="color:#0d6efd;">{WebUtility.HtmlEncode(actionText)}</a></p>
            </body>
            </html>
            """;
    }
}
