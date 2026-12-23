using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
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
    public async Task Activity_title_and_description_are_edited_through_the_form()
    {
        var (owner, ownerId) = await web.RegisterAsync("editowner");
        var (member, memberId) = await web.RegisterAsync("editmember");
        var teamId = await web.UseAsync<ITeamService, long>(s => s.CreateTeamAsync(ownerId, "編輯活動團隊", null));
        var code = await web.QueryAsync(c => c.Teams.Where(t => t.TeamId == teamId).Select(t => t.InviteCode).SingleAsync());
        await web.UseAsync<ITeamService, bool>(s => s.JoinTeamByInviteCodeAsync(memberId, code));
        var activityId = await web.UseAsync<ITeamService, long>(s => s.CreateActivityAsync(ownerId, teamId, "原本名稱", "原本說明",
            [new() { Date = TaiwanTime.Today.AddDays(7) }]));
        var path = $"/Team/EditActivity/{activityId}";

        Assert.Contains(path, await owner.GetStringAsync($"/Team/ActivityDetail/{activityId}"));
        Assert.DoesNotContain(path, await member.GetStringAsync($"/Team/ActivityDetail/{activityId}"));
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync(path)).StatusCode);

        var (_, invalid) = await WebAppFixture.PostAsync(owner, path, new() { ["Title"] = " ", ["Description"] = "保留這段輸入" });
        Assert.Contains("請輸入活動名稱", invalid);
        Assert.Contains("保留這段輸入", invalid);

        var (response, html) = await WebAppFixture.PostAsync(owner, path, new() { ["Title"] = "新的名稱", ["Description"] = "新的說明\r\n第二行 <b>" });
        Assert.Equal($"/Team/ActivityDetail/{activityId}", response.RequestMessage!.RequestUri!.AbsolutePath);
        Assert.Contains("已更新活動名稱與說明", html);
        Assert.Contains("新的名稱", html);
        Assert.Matches("<p class=\"multiline-text[^>]*>新的說明\r?\n第二行 <b></p>", html);

        // 使用者輸入的標籤必須編碼，不可成為網頁內容
        Assert.DoesNotContain("<b>", await owner.GetStringAsync($"/Team/ActivityDetail/{activityId}"));
    }

    /// <summary>以真實的 SQL Server 鎖定衝突（錯誤 1205）驗證網站會重試，這類錯誤與短暫斷線走相同的處理。</summary>
    [SqlServerFact]
    public async Task Transaction_is_retried_after_a_real_sql_server_failure()
    {
        var (owner, _) = await web.RegisterAsync("deadlockowner");
        await WebAppFixture.PostAsync(owner, "/Team/Create", new() { ["TeamName"] = "鎖定衝突團隊" });
        var team = await web.QueryAsync(c => c.Teams.SingleAsync(t => t.TeamName == "鎖定衝突團隊"));
        var (_, memberId) = await web.RegisterAsync("deadlockmember");
        await web.UseAsync<ITeamService>(s => s.JoinTeamByInviteCodeAsync(memberId, team.InviteCode));
        await web.UseAsync<ITeamService>(s => s.CreateActivityAsync(memberId, team.TeamId, "鎖定衝突活動", null,
            [new() { Date = TaiwanTime.Today.AddDays(7) }]));

        var connectionString = await web.QueryAsync(c => Task.FromResult(c.Database.GetConnectionString()));
        await using var other = new SqlConnection(connectionString);
        await other.OpenAsync();
        await using var blocking = other.BeginTransaction();
        async Task<object?> RunAsync(string sql, SqlConnection connection)
        {
            await using var command = new SqlCommand(sql, connection, connection == other ? blocking : null);
            command.Parameters.AddWithValue("@team", team.TeamId);
            command.Parameters.AddWithValue("@spid", other.ServerProcessId);
            return await command.ExecuteScalarAsync();
        }

        // 另一個連線先鎖住活動，等網站卡在這裡之後，再去要網站已鎖住的成員資料
        await RunAsync("UPDATE TeamActivities SET Title = Title WHERE TeamId = @team", other);
        var leaving = web.UseAsync<ITeamSettingsService>(s => s.LeaveTeamAsync(memberId, team.TeamId));
        await using (var monitor = new SqlConnection(connectionString))
        {
            await monitor.OpenAsync();
            for (var i = 0; (int)(await RunAsync("SELECT COUNT(*) FROM sys.dm_exec_requests WHERE blocking_session_id = @spid", monitor))! == 0; i++)
            {
                Assert.True(i < 100, "網站沒有被鎖住，無法製造衝突。");
                await Task.Delay(100);
            }
        }
        await RunAsync("SET DEADLOCK_PRIORITY HIGH; UPDATE TeamMembers SET Role = Role WHERE TeamId = @team", other);
        await blocking.RollbackAsync();

        await leaving;
        Assert.False(await web.QueryAsync(c => c.TeamMembers.AnyAsync(m => m.UserId == memberId)));
    }

    [SqlServerFact]
    public async Task Dates_are_in_traditional_chinese_on_an_english_host()
    {
        // 讓伺服器端沿用這裡的英文語系，模擬英文主機；必須在建立連線前設定才有效
        var hostCulture = CultureInfo.CurrentCulture;
        web.App.Server.PreserveExecutionContext = true;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
        try
        {
            var (browser, _) = await web.RegisterAsync("englishhost");
            browser.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en-US");
            var html = WebUtility.HtmlDecode(await browser.GetStringAsync("/Personal/Calendar?year=2027&month=1"));
            Assert.Contains("設定 1 月 1 日 (週五) 的狀態", html);
        }
        finally
        {
            CultureInfo.CurrentCulture = hostCulture;
            web.App.Server.PreserveExecutionContext = false;
        }
    }

    [SqlServerFact]
    public async Task Home_page_shows_the_site_name_and_icons_that_exist()
    {
        using var visitor = web.CreateBrowser();
        var html = WebUtility.HtmlDecode(await visitor.GetStringAsync("/"));
        Assert.Contains("<title>TeamSchedule｜團隊排程</title>", html);
        Assert.Contains("嘿！有空嗎？</h1>", html);

        var icons = Regex.Matches(html, "<link rel=\"(?:apple-touch-)?icon\" href=\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(3, icons.Count);
        foreach (var icon in icons)
        {
            var response = await visitor.GetAsync(icon);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.StartsWith("image/", response.Content.Headers.ContentType?.MediaType);
        }
    }

    [SqlServerFact]
    public async Task Error_responses_show_a_page_with_navigation()
    {
        using var visitor = web.CreateBrowser();
        await AssertErrorPageAsync(await visitor.GetAsync("/no-such-page"), HttpStatusCode.NotFound, "找不到這個頁面");
        await AssertErrorPageAsync(await visitor.GetAsync("/Home/HttpStatus/200"), HttpStatusCode.NotFound, "找不到這個頁面");

        var (owner, _) = await web.RegisterAsync("errorpagesowner");
        await WebAppFixture.PostAsync(owner, "/Team/Create", new() { ["TeamName"] = "錯誤頁測試團隊" });
        var teamId = await web.QueryAsync(c => c.Teams.Where(t => t.TeamName == "錯誤頁測試團隊").Select(t => t.TeamId).SingleAsync());

        var (member, _) = await web.RegisterAsync("errorpages");
        await AssertErrorPageAsync(await member.GetAsync("/Team/Detail/999999"), HttpStatusCode.NotFound, "找不到這個頁面");
        await AssertErrorPageAsync(await member.GetAsync($"/Team/Detail/{teamId}"), HttpStatusCode.Forbidden, "沒有權限");
        // 沒有防偽權杖的 POST 會得到沒有內容的 400
        await AssertErrorPageAsync(await member.PostAsync("/Team/Join", new FormUrlEncodedContent([])), HttpStatusCode.BadRequest, "無法處理這個操作");
    }

    [SqlServerFact]
    public async Task Home_preview_shows_candidate_dates_of_the_named_activity()
    {
        const string noTeam = "建立或加入團隊後";
        const string nextDays = "近四天的有空人數";
        const string candidates = "候選日期的有空人數";
        var (browser, _) = await web.RegisterAsync("preview");
        async Task<string> HomeAsync() => WebUtility.HtmlDecode(await browser.GetStringAsync("/"));
        static string Day(DateTime date) => $"calendar-day__date\">{date:M/d}<";

        Assert.Contains(noTeam, await HomeAsync());

        await WebAppFixture.PostAsync(browser, "/Team/Create", new() { ["TeamName"] = "預覽測試團隊" });
        var teamId = await web.QueryAsync(c => c.Teams.Where(t => t.TeamName == "預覽測試團隊").Select(t => t.TeamId).SingleAsync());
        var html = await HomeAsync();
        Assert.Contains(nextDays, html);
        Assert.Contains(Day(TaiwanTime.Today), html);

        // 同一天的兩個時段只算一天；五天中只設定最後一天有空，其餘取最早的三天
        var dates = Enumerable.Range(0, 5).Select(i => TaiwanTime.Today.AddDays(40 + i)).ToArray();
        await WebAppFixture.PostAsync(browser, $"/Team/CreateActivity?teamId={teamId}", new()
        {
            ["TeamId"] = teamId.ToString(),
            ["TeamName"] = "預覽測試團隊",
            ["Title"] = "預覽測試活動",
            ["CandidateDatesInput"] = string.Join("\n", dates.Select(d => $"{d:yyyy-MM-dd} 10:00~12:00").Append($"{dates[0]:yyyy-MM-dd} 14:00~16:00"))
        }, "/Team/CreateActivity");
        var userId = await web.QueryAsync(c => c.Users.Where(u => u.Email == "preview@example.com").Select(u => u.Id).SingleAsync());
        await web.UseAsync<IAvailabilityService>(s => s.SetDateOverrideAsync(userId, dates[4], AvailabilityStatus.Available));

        html = await HomeAsync();
        Assert.Contains(candidates, html);
        Assert.Contains("預覽測試團隊・預覽測試活動", html);
        Assert.Contains("共 5 天，顯示最多人有空的 4 天", html);
        Assert.All(new[] { dates[0], dates[1], dates[2], dates[4] }, d => Assert.Contains(Day(d), html));
        Assert.DoesNotContain(Day(dates[3]), html);
        Assert.DoesNotContain(Day(TaiwanTime.Today), html);
        Assert.Contains("等待回覆", html);

        // 六個時段只回覆一個時顯示進度，全部回覆後才是已回覆；取消的活動不再出現
        var activityId = await web.QueryAsync(c => c.TeamActivities.Where(a => a.Title == "預覽測試活動").Select(a => a.ActivityId).SingleAsync());
        var slots = await web.QueryAsync(c => c.ActivityCandidateDates.Where(d => d.ActivityId == activityId).Select(d => d.CandidateDateId).ToListAsync());
        Task ReplyAsync(IEnumerable<long> ids) => WebAppFixture.PostAsync(browser, $"/Team/ActivityDetail/{activityId}",
            ids.ToDictionary(id => $"votes[{id}]", _ => "1").Append(new("activityId", activityId.ToString())).ToDictionary(), "/Team/RespondSuggested");
        await ReplyAsync(slots.Take(1));
        Assert.Contains("已回覆 1／6", await HomeAsync());
        await ReplyAsync(slots.Skip(1));
        html = await HomeAsync();
        Assert.Contains("已回覆", html);
        Assert.DoesNotContain("已回覆 ", html);

        await web.UseAsync<ITeamService>(s => s.CancelActivityAsync(userId, activityId));
        html = await HomeAsync();
        Assert.Contains(nextDays, html);
        Assert.DoesNotContain("預覽測試活動", html);
    }

    private static async Task AssertErrorPageAsync(HttpResponseMessage response, HttpStatusCode status, string title)
    {
        var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
        Assert.Equal(status, response.StatusCode);
        Assert.Contains($"<title>{title}｜TeamSchedule</title>", html);
        Assert.Contains("我的團隊</a>", html);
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
        var date = TaiwanTime.Today.AddDays(7);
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

    /// <summary>信件在背景寄送，等到指定數量後傳回權杖。</summary>
    private static async Task<List<string>> WaitForTokensAsync(IEnumerable<(string? Email, string Token)> mails, string name, int count = 1)
    {
        for (var i = 0; ; i++)
        {
            var tokens = mails.Where(m => m.Email == $"{name}@example.com").Select(m => m.Token).ToList();
            if (tokens.Count >= count) return tokens;
            Assert.True(i < 100, "未收到信件。");
            await Task.Delay(50);
        }
    }

    private Task<string> UserIdAsync(string name) =>
        web.QueryAsync(c => c.Users.Where(u => u.UserName == $"{name}@example.com").Select(u => u.Id).SingleAsync());

    private async Task<List<string>> WaitForResetLinksAsync(string name, int count)
    {
        var userId = await UserIdAsync(name);
        return (await WaitForTokensAsync(web.Notifications.PasswordResets, name, count))
            .Select(token => $"/Identity/Account/ResetPassword?userId={userId}&code={AccountLinks.Encode(token)}").ToList();
    }

    private async Task<string> WaitForConfirmLinkAsync(string name)
    {
        var token = (await WaitForTokensAsync(web.Notifications.EmailConfirmations, name)).Last();
        return $"/Identity/Account/ConfirmEmail?userId={await UserIdAsync(name)}&code={AccountLinks.Encode(token)}";
    }

    private async Task<string> GetAsync(string path)
    {
        using var browser = web.CreateBrowser();
        return WebUtility.HtmlDecode(await browser.GetStringAsync(path));
    }

    private async Task<(string Path, string Html)> SubmitAsync(string path, HttpClient? browser = null)
    {
        using var temporary = browser == null ? web.CreateBrowser() : null;
        var (response, html) = await WebAppFixture.PostAsync(browser ?? temporary!, path, []);
        return (response.RequestMessage!.RequestUri!.AbsolutePath, html);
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
    public async Task New_account_must_confirm_email_before_signing_in()
    {
        using var browser = web.CreateBrowser();
        var (path, html) = await web.SubmitRegistrationAsync(browser, "newcomer");
        Assert.Equal("/Identity/Account/RegisterConfirmation", path);
        Assert.Contains("驗證信已寄出", html);
        Assert.Contains("Login", (await browser.GetAsync("/Personal/Calendar")).RequestMessage!.RequestUri!.AbsolutePath);

        var correct = await web.LoginAsync("newcomer");
        Assert.Equal(LoginPath, correct.Path);
        Assert.Contains("尚未驗證", correct.Html);

        // 只開啟連結（例如郵件防護軟體）不會完成驗證
        var link = await WaitForConfirmLinkAsync("newcomer");
        Assert.Contains("newcomer@example.com", await GetAsync(link));
        Assert.Contains("尚未驗證", (await web.LoginAsync("newcomer")).Html);

        var confirmed = await SubmitAsync(link);
        Assert.Equal(LoginPath, confirmed.Path);
        Assert.Contains("Email 驗證完成", confirmed.Html);
        Assert.Equal("/", (await web.LoginAsync("newcomer")).Path);
    }

    [SqlServerFact]
    public async Task Unconfirmed_account_is_hidden_and_locked_like_any_other()
    {
        await web.SubmitRegistrationAsync(web.CreateBrowser(), "pending");

        await FailLoginAsync("pending", 4);
        Assert.Contains(LockedMessage, (await web.LoginAsync("pending", "wrong-password")).Html);
        Assert.Contains(LockedMessage, (await web.LoginAsync("pending")).Html);
    }

    /// <summary>Identity 內建的頁面會對任何人顯示驗證連結，必須確保已被取代。</summary>
    [SqlServerFact]
    public async Task Confirmation_link_is_never_shown_on_the_site()
    {
        await web.SubmitRegistrationAsync(web.CreateBrowser(), "secret");

        var page = await GetAsync("/Identity/Account/RegisterConfirmation?email=secret@example.com");

        Assert.Contains("請到信箱收信", page);
        Assert.DoesNotContain("code=", page);
        Assert.DoesNotContain("userId=", page);
    }

    [SqlServerFact]
    public async Task Resending_confirmation_reveals_nothing_and_is_limited()
    {
        const string path = "/Identity/Account/ResendEmailConfirmation";
        async Task<string> ResendAsync(string name)
        {
            using var browser = web.CreateBrowser();
            return (await WebAppFixture.PostAsync(browser, path, new() { ["Input.Email"] = $"{name}@example.com" })).Html;
        }
        await web.RegisterAsync("confirmed");
        await web.SubmitRegistrationAsync(web.CreateBrowser(), "waiting");
        await web.SubmitRegistrationAsync(web.CreateBrowser(), "marker");

        var unknown = await ResendAsync("nobody");
        Assert.Contains("驗證信已寄出", unknown);
        Assert.Equal(unknown, await ResendAsync("confirmed"));
        for (var i = 0; i < 4; i++) Assert.Equal(unknown, await ResendAsync("waiting"));
        await ResendAsync("marker");

        // 註冊時 1 封，加上重寄的上限 3 封
        await WaitForTokensAsync(web.Notifications.EmailConfirmations, "marker", 2);
        Assert.Equal(4, (await WaitForTokensAsync(web.Notifications.EmailConfirmations, "waiting", 4)).Count);
        Assert.Single(await WaitForTokensAsync(web.Notifications.EmailConfirmations, "confirmed"));
    }

    /// <summary>他人搶先以您的 Email 註冊時，仍可透過重設密碼取回。</summary>
    [SqlServerFact]
    public async Task Resetting_password_also_confirms_the_email()
    {
        await web.SubmitRegistrationAsync(web.CreateBrowser(), "squatted");
        await RequestResetAsync("squatted");

        await ResetAsync((await WaitForResetLinksAsync("squatted", 1)).Single(), "owner-password");

        Assert.Equal("/", (await web.LoginAsync("squatted", "owner-password")).Path);
    }

    [SqlServerFact]
    public async Task Email_change_takes_effect_only_after_confirmation()
    {
        await web.RegisterAsync("taken");
        var (browser, userId) = await web.RegisterAsync("changer");
        async Task<string> RequestAsync(string name) => (await WebAppFixture.PostAsync(browser, "/Identity/Account/Manage/Email",
            new() { ["Input.NewEmail"] = $"{name}@example.com" }, "/Identity/Account/Manage/Email?handler=ChangeEmail")).Html;
        Task<string> CurrentAsync() => web.QueryAsync(c => c.Users.Where(u => u.Id == userId)
            .Select(u => u.UserName + "|" + u.Email + "|" + u.EmailConfirmed).SingleAsync());
        async Task<string> LinkAsync(string name) =>
            $"/Identity/Account/ConfirmEmailChange?userId={userId}&email={name}@example.com&code={AccountLinks.Encode((await WaitForTokensAsync(web.Notifications.EmailChanges, name)).Last())}";
        var original = await CurrentAsync();

        Assert.Contains("已被其他帳號使用", await RequestAsync("taken"));
        Assert.Contains("驗證信已寄到", await RequestAsync("renamed"));
        Assert.Contains("驗證信已寄到", await RequestAsync("raced"));
        Assert.Equal(original, await CurrentAsync());

        // 權杖只適用於申請時的 Email
        var link = await LinkAsync("renamed");
        Assert.Contains("這個連結無效", await GetAsync(link.Replace("renamed@", "other@")));

        // 等待驗證期間 Email 被別人註冊
        var racedLink = await LinkAsync("raced");
        await web.RegisterAsync("raced");
        Assert.Contains("已被其他帳號使用", (await SubmitAsync(racedLink)).Html);
        Assert.Equal(original, await CurrentAsync());

        // 在原本登入的瀏覽器確認，維持登入
        Assert.Equal("/Identity/Account/Manage/Email", (await SubmitAsync(link, browser)).Path);
        Assert.Equal("renamed@example.com|renamed@example.com|1", (await CurrentAsync()).Replace("True", "1"));
        Assert.Contains("這個連結無效", await GetAsync(link));
        Assert.Equal("/", (await web.LoginAsync("renamed")).Path);
    }
}

/// <summary>未設定 SMTP 的網站；與其他測試分開啟動，避免互相影響。</summary>
public class WebAppWithoutEmailTests(WebAppFixture web) : IClassFixture<WebAppFixture>
{
    [SqlServerFact]
    public async Task Accounts_work_without_verification()
    {
        web.Notifications.IsEmailConfigured = false;
        using var browser = web.CreateBrowser();

        Assert.Equal("/", (await web.SubmitRegistrationAsync(browser, "offline")).Path);
        await WebAppFixture.PostAsync(browser, "/Identity/Account/Manage/Email",
            new() { ["Input.NewEmail"] = "moved@example.com" }, "/Identity/Account/Manage/Email?handler=ChangeEmail");

        Assert.Equal("/", (await web.LoginAsync("moved")).Path);
        Assert.Empty(web.Notifications.EmailConfirmations);
        Assert.Empty(web.Notifications.EmailChanges);
    }

    [SqlServerFact]
    public async Task Health_check_does_not_wait_for_an_unresponsive_database()
    {
        using var browser = web.CreateBrowser();
        Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/health")).StatusCode);

        // 接受連線但不回應
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        web.ConnectionStringOverride = $"Server=tcp:127.0.0.1,{((IPEndPoint)listener.LocalEndpoint).Port};User Id=x;Password=x;Encrypt=False;Connect Timeout=60";
        try
        {
            var response = await browser.GetAsync("/health").WaitAsync(TimeSpan.FromSeconds(20));
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        }
        finally
        {
            web.ConnectionStringOverride = null;
        }
    }
}
