using System.Net;
using Microsoft.EntityFrameworkCore;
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
}
