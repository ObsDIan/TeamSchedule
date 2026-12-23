using System.Net;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TeamSchedule.Models;
using TeamSchedule.Services;
using TeamSchedule.ViewModels;

namespace TeamSchedule.Tests;

/// <summary>透過完整網站與 SQL Server 執行；各測試使用不同的帳號，互不影響。</summary>
public class WebAppTests(WebAppFixture web) : IClassFixture<WebAppFixture>
{
    private const string LoginPath = "/Identity/Account/Login";
    private const string LockedMessage = "帳號已暫時鎖定";

    private async Task FailLoginAsync(string name, int times)
    {
        for (var i = 0; i < times; i++)
        {
            var (path, html) = await web.LoginAsync(name, "wrong-password");
            Assert.Equal(LoginPath, path);
            Assert.Contains("帳號或密碼輸入錯誤", html);
        }
    }

    [SqlServerFact]
    public async Task Fifth_failed_login_locks_only_that_account_until_it_expires()
    {
        await web.RegisterAsync("locked");
        await web.RegisterAsync("bystander");
        await FailLoginAsync("locked", 4);

        Assert.Contains(LockedMessage, (await web.LoginAsync("locked", "wrong-password")).Html);
        var correct = await web.LoginAsync("locked");
        Assert.Equal(LoginPath, correct.Path);
        Assert.Contains(LockedMessage, correct.Html);
        Assert.Equal("/", (await web.LoginAsync("bystander")).Path);

        var lockoutEnd = await web.QueryAsync(c => c.Users.Where(u => u.Email == "locked@example.com").Select(u => u.LockoutEnd).SingleAsync());
        Assert.InRange(lockoutEnd!.Value - DateTimeOffset.UtcNow, TimeSpan.FromMinutes(13), TimeSpan.FromMinutes(15));

        // 以修改到期時間代替等待 15 分鐘
        var expired = DateTimeOffset.UtcNow.AddSeconds(-1);
        await web.QueryAsync(c => c.Users.Where(u => u.Email == "locked@example.com")
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.LockoutEnd, expired)));
        Assert.Equal("/", (await web.LoginAsync("locked")).Path);
    }

    [SqlServerFact]
    public async Task Successful_login_resets_the_failure_count()
    {
        await web.RegisterAsync("forgetful");

        await FailLoginAsync("forgetful", 4);
        Assert.Equal("/", (await web.LoginAsync("forgetful")).Path);
        await FailLoginAsync("forgetful", 4);
        Assert.Equal("/", (await web.LoginAsync("forgetful")).Path);
    }

    [SqlServerFact]
    public async Task Invite_code_attempts_are_limited_per_user()
    {
        var (_, ownerId) = await web.RegisterAsync("host");
        var teamId = await web.UseAsync<ITeamService, long>(s => s.CreateTeamAsync(ownerId, "限制測試", null));
        var code = await web.QueryAsync(c => c.Teams.Where(t => t.TeamId == teamId).Select(t => t.InviteCode).SingleAsync());
        var (guesser, guesserId) = await web.RegisterAsync("guesser");
        var (friend, _) = await web.RegisterAsync("friend");
        Task<(HttpResponseMessage Response, string Html)> JoinAsync(HttpClient browser, string inviteCode) =>
            WebAppFixture.PostAsync(browser, "/Team/Join", new() { ["InviteCode"] = inviteCode });

        for (var i = 0; i < 10; i++)
        {
            var attempt = await JoinAsync(guesser, "??????");
            Assert.Equal(HttpStatusCode.OK, attempt.Response.StatusCode);
            Assert.Contains("無效的團隊邀請碼", attempt.Html);
        }

        // 超過次數後，正確的邀請碼也不處理
        var blocked = await JoinAsync(guesser, code);
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.Response.StatusCode);
        Assert.Contains("嘗試次數過多", blocked.Html);
        Assert.False(await web.QueryAsync(c => c.TeamMembers.AnyAsync(m => m.UserId == guesserId)));

        Assert.Equal("/Team", (await JoinAsync(friend, code)).Response.RequestMessage!.RequestUri!.AbsolutePath);
        Assert.Equal(2, await web.QueryAsync(c => c.TeamMembers.CountAsync(m => m.TeamId == teamId)));
    }

    /// <summary>SQL Server 的連帶刪除規則與 SQLite 不同，刪除流程需在此驗證。</summary>
    [SqlServerFact]
    public async Task Deleting_votes_accounts_and_teams_works_on_sql_server()
    {
        var (_, ownerId) = await web.RegisterAsync("leader");
        var (_, memberId) = await web.RegisterAsync("leaver");
        var date = DateTime.Today.AddDays(7);
        var overnight = new ActivityCandidateDateInput { Date = date, StartTime = TimeSpan.FromHours(22), EndTime = TimeSpan.FromHours(2) };
        var teamId = await web.UseAsync<ITeamService, long>(s => s.CreateTeamAsync(ownerId, "刪除測試", null));
        var code = await web.QueryAsync(c => c.Teams.Where(t => t.TeamId == teamId).Select(t => t.InviteCode).SingleAsync());
        await web.UseAsync<ITeamService>(s => s.JoinTeamByInviteCodeAsync(memberId, code));
        var activityId = await web.UseAsync<ITeamService, long>(s =>
            s.CreateActivityAsync(ownerId, teamId, "活動", null, [new() { Date = date }, overnight]));
        var ids = await web.QueryAsync(c => c.ActivityCandidateDates.Where(d => d.ActivityId == activityId)
            .OrderBy(d => d.StartTime).Select(d => d.CandidateDateId).ToListAsync());
        foreach (var userId in new[] { ownerId, memberId })
        {
            await web.UseAsync<ITeamService>(s => s.RespondUnansweredAsync(userId, activityId, ids.ToDictionary(id => id, _ => ActivityResponseStatus.Join)));
        }
        Task<int> VotesAsync() => web.QueryAsync(c => c.ActivityResponses.CountAsync(r => r.ActivityId == activityId));

        // 移除有投票的時段
        await web.UseAsync<ITeamService>(s => s.UpdateCandidatesAsync(ownerId, activityId, [overnight]));
        Assert.Equal(2, await VotesAsync());

        // 定案後刪除參加者的帳號
        await web.UseAsync<ITeamService>(s => s.ConfirmActivityAsync(ownerId, activityId, ids[1]));
        Assert.True(await web.UseAsync<IAccountDeletionService, bool>(s => s.DeleteAccountAsync(memberId)));
        Assert.False(await web.QueryAsync(c => c.Users.AnyAsync(u => u.Id == memberId)));
        Assert.Equal(1, await VotesAsync());

        await web.UseAsync<ITeamSettingsService>(s => s.DeleteTeamAsync(ownerId, teamId));
        Assert.False(await web.QueryAsync(c => c.Teams.AnyAsync(t => t.TeamId == teamId)));
        Assert.Equal(0, await VotesAsync());
    }

    private const string ForgotPath = "/Identity/Account/ForgotPassword";

    private async Task<string> RequestResetAsync(string name)
    {
        using var browser = web.CreateBrowser();
        return (await WebAppFixture.PostAsync(browser, ForgotPath, new() { ["Input.Email"] = $"{name}@example.com" })).Html;
    }

    /// <summary>信件在背景寄送，等到指定數量後傳回重設頁網址。</summary>
    private async Task<List<string>> WaitForResetLinksAsync(string name, int count)
    {
        var userId = await web.QueryAsync(c => c.Users.Where(u => u.UserName == $"{name}@example.com").Select(u => u.Id).SingleAsync());
        for (var i = 0; ; i++)
        {
            var mails = web.Notifications.PasswordResets.Where(m => m.Email == $"{name}@example.com").ToList();
            if (mails.Count >= count)
            {
                return mails.Select(m => $"/Identity/Account/ResetPassword?userId={userId}&code={WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes(m.Token))}").ToList();
            }
            Assert.True(i < 100, "未收到重設信。");
            await Task.Delay(50);
        }
    }

    private async Task<(string Path, string Html)> ResetAsync(string link, string password, string? confirm = null)
    {
        using var browser = web.CreateBrowser();
        var (response, html) = await WebAppFixture.PostAsync(browser, link, new() { ["Input.Password"] = password, ["Input.ConfirmPassword"] = confirm ?? password });
        return (response.RequestMessage!.RequestUri!.AbsolutePath, html);
    }

    [SqlServerFact]
    public async Task Reset_link_changes_password_once_and_clears_lockout()
    {
        await web.RegisterAsync("forgot");
        await FailLoginAsync("forgot", 4);
        await web.LoginAsync("forgot", "wrong-password");
        await RequestResetAsync("forgot");
        var link = (await WaitForResetLinksAsync("forgot", 1)).Single();

        // 確認密碼不符或太短時不變更，連結仍可使用
        Assert.Contains("不相符", (await ResetAsync(link, "new-password", "different")).Html);
        Assert.Contains("至少為 6", (await ResetAsync(link, "abc")).Html);

        var (path, html) = await ResetAsync(link, "new-password");
        Assert.Equal(LoginPath, path);
        Assert.Contains("密碼已重設", html);
        Assert.Equal("/", (await web.LoginAsync("forgot", "new-password")).Path);
        Assert.Contains("帳號或密碼輸入錯誤", (await web.LoginAsync("forgot")).Html);

        using var browser = web.CreateBrowser();
        Assert.Contains("已經使用過", WebUtility.HtmlDecode(await browser.GetStringAsync(link)));
    }

    [SqlServerFact]
    public async Task Reset_link_cannot_be_used_for_another_account()
    {
        await web.RegisterAsync("attacker");
        var (_, victimId) = await web.RegisterAsync("victim");
        await RequestResetAsync("attacker");
        var link = (await WaitForResetLinksAsync("attacker", 1)).Single();
        using var browser = web.CreateBrowser();

        foreach (var forged in new[] { link.Split('?')[0] + $"?userId={victimId}&code=" + link.Split("code=")[1], link + "x", link.Split('?')[0] })
        {
            Assert.Contains("這個連結無效", WebUtility.HtmlDecode(await browser.GetStringAsync(forged)));
        }
        Assert.Equal("/", (await web.LoginAsync("victim")).Path);
    }

    [SqlServerFact]
    public async Task Forgot_password_does_not_reveal_accounts_and_limits_mails()
    {
        await web.RegisterAsync("spammed");
        await web.RegisterAsync("later");

        var unknown = await RequestResetAsync("nobody");
        Assert.Contains("如果這個 Email 有註冊帳號", unknown);
        for (var i = 0; i < 4; i++) Assert.Equal(unknown, await RequestResetAsync("spammed"));
        await RequestResetAsync("later");

        await WaitForResetLinksAsync("later", 1);
        Assert.Equal(3, (await WaitForResetLinksAsync("spammed", 3)).Count);
        Assert.DoesNotContain(web.Notifications.PasswordResets, m => m.Email == "nobody@example.com");
        Assert.Equal(TimeSpan.FromHours(1), web.App.Services.GetRequiredService<IOptions<DataProtectionTokenProviderOptions>>().Value.TokenLifespan);
    }

    [SqlServerFact]
    public async Task Changing_email_to_one_in_use_leaves_the_account_unchanged()
    {
        await web.RegisterAsync("taken");
        var (browser, userId) = await web.RegisterAsync("changer");

        Task ChangeAsync(string email) => WebAppFixture.PostAsync(browser, "/Identity/Account/Manage/Email", new() { ["Input.NewEmail"] = email },
            "/Identity/Account/Manage/Email?handler=ChangeEmail");
        Task<string> CurrentAsync() => web.QueryAsync(c => c.Users.Where(u => u.Id == userId).Select(u => u.UserName + "|" + u.Email).SingleAsync());

        await ChangeAsync("taken@example.com");
        Assert.Equal("changer@example.com|changer@example.com", await CurrentAsync());

        await ChangeAsync("renamed@example.com");
        Assert.Equal("renamed@example.com|renamed@example.com", await CurrentAsync());
    }
}
