using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using TeamSchedule.Models;
using TeamSchedule.Services;
using TeamSchedule.ViewModels;

namespace TeamSchedule.Tests;

public sealed class AccountDeletionServiceTests : IDisposable
{
    private static readonly ActivityCandidateDateInput Candidate = new() { Date = DateTime.Today.AddDays(7) };

    private readonly TestDatabase _db = new();

    public void Dispose() => _db.Dispose();

    private async Task<T> RunAsync<T>(Func<AccountDeletionService, Task<T>> action)
    {
        await using var context = _db.CreateContext();
        return await action(new AccountDeletionService(context, NullLogger<AccountDeletionService>.Instance));
    }

    private Task RunAsync(Func<AccountDeletionService, Task> action) =>
        RunAsync(async service => { await action(service); return true; });

    private Task<bool> UserExistsAsync(string userId) =>
        _db.QueryAsync(c => c.Users.AnyAsync(u => u.Id == userId));

    /// <summary>member 有投票、參加紀錄、單日覆寫與每週預設。</summary>
    private async Task<(long TeamId, long ActivityId)> SetUpAsync(string activityCreator)
    {
        await _db.AddUsersAsync("owner", "member");
        var teamId = await _db.AddTeamAsync("owner", "member");
        var (activityId, ids) = await _db.AddActivityAsync(activityCreator, teamId, "活動", Candidate);
        foreach (var userId in new[] { "owner", "member" })
        {
            await _db.TeamAsync(s => s.RespondActivityAsync(userId, activityId, ids[0], ActivityResponseStatus.Join));
        }
        await _db.TeamAsync(s => s.ConfirmActivityAsync("owner", activityId, ids[0]));
        await _db.AvailabilityAsync(s => s.SetDateOverrideAsync("member", DateTime.Today, AvailabilityStatus.Busy));
        await _db.AvailabilityAsync(s => s.SaveWeeklyAvailabilityAsync("member",
            Enumerable.Range(0, 7).ToDictionary(d => d, _ => AvailabilityStatus.Busy)));
        return (teamId, activityId);
    }

    [Fact]
    public async Task Member_is_deleted_with_personal_records_only()
    {
        await SetUpAsync(activityCreator: "owner");

        Assert.True(await RunAsync(s => s.DeleteAccountAsync("member")));

        Assert.False(await UserExistsAsync("member"));
        await using var context = _db.CreateContext();
        Assert.Empty(context.UserDateOverrides);
        Assert.Empty(context.UserWeeklyAvailabilities);
        Assert.Equal("owner", Assert.Single(context.TeamMembers).UserId);
        Assert.Equal("owner", Assert.Single(context.ActivityResponses).UserId);
        Assert.Equal("owner", Assert.Single(context.ActivityParticipants).UserId);
        Assert.Single(context.TeamActivities);
    }

    [Fact]
    public async Task Owner_is_blocked_until_team_is_transferred()
    {
        var (teamId, _) = await SetUpAsync(activityCreator: "owner");
        Assert.False(await RunAsync(s => s.DeleteAccountAsync("owner")));
        Assert.Equal(2, await _db.QueryAsync(c => c.TeamMembers.CountAsync()));

        await RunAsync(s => s.TransferTeamAsync("owner", teamId, "member"));

        // 轉移團隊後，自己建立的活動仍需轉移
        Assert.False(await RunAsync(s => s.DeleteAccountAsync("owner")));
        await RunAsync(s => s.TransferCreatedActivitiesAsync("owner"));
        Assert.True(await RunAsync(s => s.DeleteAccountAsync("owner")));

        await using var context = _db.CreateContext();
        Assert.Equal("member", Assert.Single(context.Teams).OwnerUserId);
        Assert.Equal(TeamRole.Owner, Assert.Single(context.TeamMembers).Role);
        Assert.Equal("member", Assert.Single(context.TeamActivities).CreatedBy);
    }

    [Fact]
    public async Task Activity_creator_is_blocked_until_activities_are_transferred()
    {
        var (_, activityId) = await SetUpAsync(activityCreator: "member");
        Assert.False(await RunAsync(s => s.DeleteAccountAsync("member")));

        await RunAsync(s => s.TransferCreatedActivitiesAsync("member"));

        Assert.True(await RunAsync(s => s.DeleteAccountAsync("member")));
        Assert.Equal("owner", await _db.QueryAsync(c => c.TeamActivities
            .Where(a => a.ActivityId == activityId).Select(a => a.CreatedBy).SingleAsync()));
    }

    [Fact]
    public async Task Deleting_team_removes_its_data_but_not_other_teams_or_users()
    {
        var (teamId, _) = await SetUpAsync(activityCreator: "member");
        var otherTeamId = await _db.AddTeamAsync("member");

        await RunAsync(s => s.DeleteTeamAsync("owner", teamId));

        await using var context = _db.CreateContext();
        Assert.Equal(otherTeamId, Assert.Single(context.Teams).TeamId);
        Assert.Equal(otherTeamId, Assert.Single(context.TeamMembers).TeamId);
        Assert.Empty(context.TeamActivities);
        Assert.Empty(context.ActivityResponses);
        Assert.Empty(context.ActivityParticipants);
        Assert.Equal(2, await context.Users.CountAsync());
    }

    [Fact]
    public async Task Only_owner_can_transfer_or_delete_team_and_successor_must_be_another_member()
    {
        var (teamId, _) = await SetUpAsync(activityCreator: "owner");
        await _db.AddUsersAsync("outsider");

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => RunAsync(s => s.DeleteTeamAsync("member", teamId)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => RunAsync(s => s.TransferTeamAsync("member", teamId, "member")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(s => s.TransferTeamAsync("owner", teamId, "outsider")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(s => s.TransferTeamAsync("owner", teamId, "owner")));
    }

    [Fact]
    public async Task Failed_deletion_restores_personal_records()
    {
        await SetUpAsync(activityCreator: "owner");
        await _db.ExecuteAsync("CREATE TRIGGER fail_user BEFORE DELETE ON AspNetUsers BEGIN SELECT RAISE(ABORT, 'forced'); END;");

        Assert.False(await RunAsync(s => s.DeleteAccountAsync("member")));

        Assert.True(await UserExistsAsync("member"));
        Assert.Equal(2, await _db.QueryAsync(c => c.TeamMembers.CountAsync()));
        Assert.Equal(2, await _db.QueryAsync(c => c.ActivityResponses.CountAsync()));
        Assert.Equal(2, await _db.QueryAsync(c => c.ActivityParticipants.CountAsync()));
    }
}
