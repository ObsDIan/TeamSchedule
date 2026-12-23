using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TeamSchedule.Models;
using TeamSchedule.Services;

namespace TeamSchedule.Tests;

public class NotificationServiceTests
{
    [Theory]
    [InlineData(null, null, "整天")]
    [InlineData("19:00", null, "19:00")]
    [InlineData("14:00", "17:00", "14:00~17:00")]
    [InlineData("22:00", "02:00", "22:00~隔日02:00")]
    public async Task Confirmed_mail_contains_date_and_time(string? start, string? end, string expectedTime)
    {
        var activity = new TeamActivity
        {
            ActivityId = 42,
            Title = "聚會 <A>",
            Team = new Team { TeamName = "測試團隊" },
            FinalDate = new DateTime(2027, 1, 15),
            FinalStartTime = start is null ? null : TimeSpan.Parse(start),
            FinalEndTime = end is null ? null : TimeSpan.Parse(end)
        };

        var (recipients, headers, body) = await CaptureMailAsync(service => service.SendActivityConfirmedAsync(activity,
        [
            new ApplicationUser { Email = "a@example.com", DisplayName = "甲" },
            new ApplicationUser { Email = null },
            new ApplicationUser { Email = "b@example.com", DisplayName = "乙" }
        ]));

        // 寄件地址本身也會收到一份，其他人的地址不能出現在標頭
        Assert.Equal(["noreply@example.com", "a@example.com", "b@example.com"], recipients);
        Assert.DoesNotContain("a@example.com", headers);
        Assert.DoesNotContain("b@example.com", headers);
        Assert.Contains("href=\"https://schedule.example/Team/ActivityDetail/42\"", body);
        Assert.Contains("<strong>定案日期：</strong>2027-01-15", body);
        Assert.Contains($"<strong>時間：</strong>{expectedTime}</li>", body);
        Assert.Contains("聚會 &lt;A&gt;", body);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cancelled_mail_contains_original_date_only_when_confirmed(bool wasConfirmed)
    {
        var activity = new TeamActivity { ActivityId = 42, Title = "聚會", Status = ActivityStatus.Cancelled };
        if (wasConfirmed)
        {
            activity.FinalDate = new DateTime(2027, 1, 15);
            activity.FinalStartTime = TimeSpan.FromHours(14);
            activity.FinalEndTime = TimeSpan.FromHours(17);
        }

        var (_, _, body) = await CaptureMailAsync(service => service.SendActivityCancelledAsync(activity,
            [new ApplicationUser { Email = "a@example.com", DisplayName = "甲" }]));

        Assert.Equal(wasConfirmed, body.Contains("<strong>原定日期：</strong>2027-01-15"));
        Assert.Equal(wasConfirmed, body.Contains("<strong>時間：</strong>14:00~17:00</li>"));
        Assert.Contains("/Team/ActivityDetail/42", body);
    }

    [Fact]
    public async Task Voting_mails_list_upcoming_slots_and_link_to_the_activity()
    {
        var today = TaiwanTime.Today;
        var activity = new TeamActivity { ActivityId = 42, Title = "聚會", Description = "帶 <水>\r\n穿球鞋", Team = new Team { TeamName = "測試團隊" } };
        activity.CandidateDates.Add(new ActivityCandidateDate { CandidateDate = today.AddDays(-1) });
        for (var i = 12; i >= 1; i--)
        {
            activity.CandidateDates.Add(new ActivityCandidateDate { CandidateDate = today.AddDays(i), StartTime = TimeSpan.FromHours(18), EndTime = TimeSpan.FromHours(21) });
        }
        ApplicationUser[] recipients = [new() { Email = "a@example.com", DisplayName = "甲" }, new() { Email = "b@example.com", DisplayName = "乙" }];

        var created = await CaptureMailAsync(service => service.SendActivityCreatedAsync(activity, "小明", recipients));
        var reminded = false;
        var reminder = await CaptureMailAsync(async service => reminded = await service.SendVoteReminderAsync(activity, recipients));

        Assert.True(reminded);
        Assert.Contains("<strong>發起人：</strong>小明", created.Body);
        Assert.Contains("帶 &lt;水&gt;<br>穿球鞋</li>", created.Body);
        Assert.All([created, reminder], mail =>
        {
            Assert.Equal(["noreply@example.com", "a@example.com", "b@example.com"], mail.Recipients);
            Assert.DoesNotContain("a@example.com", mail.Headers);
            Assert.Contains("href=\"https://schedule.example/Team/ActivityDetail/42\"", mail.Body);
            Assert.Matches($"候選時段：</strong>{today.AddDays(1):yyyy-MM-dd} .*18:00~21:00.*，另有 2 個</li>", mail.Body);
            Assert.DoesNotContain($"{today.AddDays(-1):yyyy-MM-dd}", mail.Body);
            Assert.DoesNotContain($"{today.AddDays(11):yyyy-MM-dd}", mail.Body);
        });
    }

    [Fact]
    public async Task Unresponsive_mail_server_does_not_block_forever()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var service = new NotificationService(CreateConfiguration(listener), NullLogger<NotificationService>.Instance);

        // 伺服器接受連線但從不回應
        var sent = await service.SendVoteReminderAsync(new TeamActivity { Title = "聚會" }, [new ApplicationUser { Email = "a@example.com" }])
            .WaitAsync(TimeSpan.FromSeconds(25));

        Assert.False(sent);
    }

    [Fact]
    public async Task Password_reset_mail_goes_only_to_the_account_owner()
    {
        var user = new ApplicationUser { Id = "user-1", UserName = "a@example.com", Email = "a@example.com", DisplayName = "甲" };

        var (recipients, _, body) = await CaptureMailAsync(service => service.SendPasswordResetAsync(user, "a+b/c="));

        // 寄件信箱不可收到重設連結
        Assert.Equal(["a@example.com"], recipients);
        var link = WebUtility.HtmlDecode(Regex.Match(body, "href=\"(.+?)\"").Groups[1].Value);
        Assert.StartsWith("https://schedule.example/Identity/Account/ResetPassword?userId=user-1&code=", link);
        Assert.Equal("a+b/c=", Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(link.Split("code=")[1])));
    }

    [Fact]
    public async Task Verification_mails_go_to_the_address_being_verified()
    {
        var user = new ApplicationUser { Id = "user-1", UserName = "a@example.com", Email = "a@example.com", DisplayName = "甲" };

        var confirm = await CaptureMailAsync(service => service.SendEmailConfirmationAsync(user, "token"));
        var change = await CaptureMailAsync(service => service.SendEmailChangeAsync(user, "new+1@example.com", "token"));

        Assert.Equal(["a@example.com"], confirm.Recipients);
        Assert.Contains("https://schedule.example/Identity/Account/ConfirmEmail?userId=user-1&amp;code=", confirm.Body);
        Assert.Equal(["new+1@example.com"], change.Recipients);
        Assert.Contains("https://schedule.example/Identity/Account/ConfirmEmailChange?userId=user-1&amp;code=", change.Body);
        Assert.Contains("&amp;email=new%2B1@example.com", change.Body);
    }

    [Fact]
    public async Task Missing_smtp_settings_skip_sending()
    {
        var service = new NotificationService(new ConfigurationBuilder().Build(), NullLogger<NotificationService>.Instance);

        Assert.False(service.IsEmailConfigured);
        await service.SendPasswordResetAsync(new ApplicationUser { Email = "a@example.com" }, "token");
    }

    private static IConfiguration CreateConfiguration(TcpListener listener) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Smtp:Host"] = "127.0.0.1",
            ["Smtp:Port"] = ((IPEndPoint)listener.LocalEndpoint).Port.ToString(),
            ["Smtp:From"] = "noreply@example.com",
            ["Smtp:EnableSsl"] = "false",
            ["SiteUrl"] = "https://schedule.example/"
        }).Build();

    /// <summary>以本機的簡易 SMTP 伺服器接收一封信，不會寄到外部。</summary>
    private static async Task<(List<string> Recipients, string Headers, string Body)> CaptureMailAsync(Func<NotificationService, Task> send)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var configuration = CreateConfiguration(listener);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var received = ReceiveAsync(listener, timeout.Token);
        await send(new NotificationService(configuration, NullLogger<NotificationService>.Instance)).WaitAsync(timeout.Token);
        return await received;
    }

    private static async Task<(List<string> Recipients, string Headers, string Body)> ReceiveAsync(TcpListener listener, CancellationToken token)
    {
        using var client = await listener.AcceptTcpClientAsync(token);
        using var reader = new StreamReader(client.GetStream(), Encoding.ASCII);
        await using var writer = new StreamWriter(client.GetStream(), Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };
        var recipients = new List<string>();

        await writer.WriteLineAsync("220 test");
        while (await reader.ReadLineAsync(token) is { } command)
        {
            if (command.StartsWith("RCPT TO:", StringComparison.OrdinalIgnoreCase))
            {
                recipients.Add(Regex.Match(command, "<(.+?)>").Groups[1].Value);
            }
            else if (command == "DATA")
            {
                await writer.WriteLineAsync("354 go");
                var message = new StringBuilder();
                while (await reader.ReadLineAsync(token) is { } line && line != ".") message.Append(line).Append('\n');
                await writer.WriteLineAsync("250 ok");

                var parts = message.ToString().Split("\n\n", 2);
                Assert.Contains("base64", parts[0], StringComparison.OrdinalIgnoreCase);
                return (recipients, parts[0], Encoding.UTF8.GetString(Convert.FromBase64String(parts[1].Replace("\n", ""))));
            }

            await writer.WriteLineAsync("250 ok");
        }

        throw new InvalidOperationException("未收到信件內容。");
    }
}
