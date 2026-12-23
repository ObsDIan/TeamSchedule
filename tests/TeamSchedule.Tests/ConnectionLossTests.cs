using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TeamSchedule.Data;
using TeamSchedule.Models;
using TeamSchedule.Services;
using TeamSchedule.ViewModels;

namespace TeamSchedule.Tests;

/// <summary>提交交易時斷線一次，結果必須與沒有斷線時相同。</summary>
public sealed class ConnectionLossTests : IDisposable
{
    private static readonly ActivityCandidateDateInput First = new() { Date = TaiwanTime.Today.AddDays(7) };
    private static readonly ActivityCandidateDateInput Second = new() { Date = TaiwanTime.Today.AddDays(8) };

    private readonly TestDatabase _db = new();

    public void Dispose()
    {
        Assert.Equal(1, _db.ConnectionLoss.Count);
        _db.Dispose();
    }

    private async Task<(long TeamId, long ActivityId, List<long> CandidateIds)> SetUpAsync(string activityCreator = "owner")
    {
        await _db.AddUsersAsync("owner", "member");
        var teamId = await _db.AddTeamAsync("owner", "member");
        var (activityId, ids) = await _db.AddActivityAsync(activityCreator, teamId, "活動", First, Second);
        await _db.TeamAsync(s => s.RespondActivityAsync("member", activityId, ids[0], ActivityResponseStatus.Join));
        await _db.TeamAsync(s => s.RespondActivityAsync("owner", activityId, ids[1], ActivityResponseStatus.Join));
        await _db.TeamAsync(s => s.ConfirmActivityAsync("owner", activityId, ids[0]));
        _db.Notifications.Confirmed.Clear();
        return (teamId, activityId, ids);
    }

    private async Task RunSettingsAsync(Func<TeamSettingsService, Task> action)
    {
        await using var context = _db.CreateContext();
        await action(new TeamSettingsService(context));
    }

    [Theory, InlineData(LossPoint.BeforeCommit), InlineData(LossPoint.AfterCommit)]
    public async Task Confirming_saves_everything_and_notifies_once(LossPoint point)
    {
        var (_, activityId, ids) = await SetUpAsync();

        _db.ConnectionLoss.At(point);
        await _db.TeamAsync(s => s.ConfirmActivityAsync("owner", activityId, ids[1]));

        await using var context = _db.CreateContext();
        var activity = await context.TeamActivities.SingleAsync();
        Assert.Equal(ActivityStatus.Confirmed, activity.Status);
        Assert.Equal(Second.Date, activity.FinalDate);
        Assert.Equal("owner", Assert.Single(context.ActivityParticipants).UserId);
        Assert.Single(_db.Notifications.Confirmed);
    }

    [Theory, InlineData(LossPoint.BeforeCommit), InlineData(LossPoint.AfterCommit)]
    public async Task Leaving_team_succeeds(LossPoint point)
    {
        var (teamId, _, _) = await SetUpAsync(activityCreator: "member");

        _db.ConnectionLoss.At(point);
        await RunSettingsAsync(s => s.LeaveTeamAsync("member", teamId));

        await using var context = _db.CreateContext();
        Assert.Equal("owner", Assert.Single(context.TeamMembers).UserId);
        Assert.Equal("owner", Assert.Single(context.ActivityResponses).UserId);
        Assert.Empty(context.ActivityParticipants);
        Assert.Equal("owner", (await context.TeamActivities.SingleAsync()).CreatedBy);
    }

    [Theory, InlineData(LossPoint.BeforeCommit), InlineData(LossPoint.AfterCommit)]
    public async Task Deleting_team_succeeds(LossPoint point)
    {
        var (teamId, _, _) = await SetUpAsync();

        _db.ConnectionLoss.At(point);
        await RunSettingsAsync(s => s.DeleteTeamAsync("owner", teamId));

        await using var context = _db.CreateContext();
        Assert.Empty(context.Teams);
        Assert.Empty(context.TeamActivities);
        Assert.Empty(context.ActivityResponses);
    }

    [Theory, InlineData(LossPoint.BeforeCommit), InlineData(LossPoint.AfterCommit)]
    public async Task Deleting_account_reports_success(LossPoint point)
    {
        await SetUpAsync();

        _db.ConnectionLoss.At(point);
        await using (var context = _db.CreateContext())
        {
            var service = new AccountDeletionService(context, NullLogger<AccountDeletionService>.Instance);
            Assert.True(await service.DeleteAccountAsync("member"));
        }

        Assert.Equal("owner", await _db.QueryAsync(c => c.Users.Select(u => u.Id).SingleAsync()));
    }

    [Theory, InlineData(LossPoint.BeforeCommit), InlineData(LossPoint.AfterCommit)]
    public async Task Changing_email_updates_both_fields(LossPoint point)
    {
        await using var provider = new ServiceCollection()
            .AddLogging()
            .AddDataProtection().Services
            .AddScoped(_ => _db.CreateContext())
            .AddIdentityCore<ApplicationUser>()
            .AddEntityFrameworkStores<ApplicationDbContext>()
            .AddDefaultTokenProviders().Services
            .AddScoped<EmailChangeService>()
            .BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = new ApplicationUser { UserName = "old@example.com", Email = "old@example.com", DisplayName = "使用者" };
        Assert.True((await users.CreateAsync(user)).Succeeded);

        _db.ConnectionLoss.At(point);
        Assert.True(await scope.ServiceProvider.GetRequiredService<EmailChangeService>().ChangeAsync(user, "new@example.com"));

        var saved = await _db.QueryAsync(c => c.Users.SingleAsync());
        Assert.Equal("new@example.com", saved.UserName);
        Assert.Equal("new@example.com", saved.Email);
        Assert.True(saved.EmailConfirmed);
    }
}
