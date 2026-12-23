using Microsoft.EntityFrameworkCore;
using TeamSchedule.Models;
using TeamSchedule.Services;
using TeamSchedule.ViewModels;

namespace TeamSchedule.Tests;

public sealed class TeamSettingsServiceTests : IDisposable
{
    private static readonly DateTime Day = TaiwanTime.Today.AddDays(7);

    private readonly TestDatabase _db = new();

    public void Dispose() => _db.Dispose();

    private async Task RunAsync(Func<TeamSettingsService, Task> action)
    {
        await using var context = _db.CreateContext();
        await action(new TeamSettingsService(context));
    }

    /// <summary>member 建立一個已定案活動，兩人都投票參加。</summary>
    private async Task<(long TeamId, long ActivityId, long CandidateId)> SetUpAsync()
    {
        await _db.AddUsersAsync("owner", "member", "outsider");
        var teamId = await _db.AddTeamAsync("owner", "member");
        var (activityId, ids) = await _db.AddActivityAsync("member", teamId, "活動", new ActivityCandidateDateInput { Date = Day });
        foreach (var userId in new[] { "owner", "member" })
        {
            await _db.TeamAsync(s => s.RespondActivityAsync(userId, activityId, ids[0], ActivityResponseStatus.Join));
        }
        await _db.TeamAsync(s => s.ConfirmActivityAsync("member", activityId, ids[0]));
        return (teamId, activityId, ids[0]);
    }

    private async Task AssertMemberGoneAsync(long activityId, long candidateId)
    {
        await using var context = _db.CreateContext();
        Assert.Equal("owner", Assert.Single(context.TeamMembers).UserId);
        Assert.Equal("owner", Assert.Single(context.ActivityResponses).UserId);
        Assert.Equal("owner", Assert.Single(context.ActivityParticipants).UserId);
        Assert.Equal("owner", Assert.Single(context.TeamActivities).CreatedBy);
        Assert.Null(await _db.AvailabilityAsync(s => s.GetFinalStatusAsync("member", Day)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            _db.TeamAsync(s => s.ConfirmActivityAsync("member", activityId, candidateId)));
    }

    [Fact]
    public async Task Owner_can_update_name_and_set_or_clear_description()
    {
        var (teamId, _, _) = await SetUpAsync();

        await RunAsync(s => s.UpdateTeamAsync("owner", teamId, " 新名稱 ", " 新說明 "));
        var team = await _db.QueryAsync(c => c.Teams.SingleAsync());
        Assert.Equal(("新名稱", "新說明"), (team.TeamName, team.Description));

        await RunAsync(s => s.UpdateTeamAsync("owner", teamId, "新名稱", "  "));
        Assert.Null(await _db.QueryAsync(c => c.Teams.Select(t => t.Description).SingleAsync()));
    }

    [Fact]
    public async Task Resetting_invite_code_invalidates_old_code()
    {
        var (teamId, _, _) = await SetUpAsync();
        var oldCode = await _db.QueryAsync(c => c.Teams.Select(t => t.InviteCode).SingleAsync());

        await RunAsync(s => s.ResetInviteCodeAsync("owner", teamId));

        Assert.False(await _db.TeamAsync(s => s.JoinTeamByInviteCodeAsync("outsider", oldCode)));
    }

    [Fact]
    public async Task Removing_member_clears_team_records_and_activity_permissions()
    {
        var (teamId, activityId, candidateId) = await SetUpAsync();
        await RunAsync(s => s.RemoveMemberAsync("owner", teamId, "member"));
        await AssertMemberGoneAsync(activityId, candidateId);
    }

    [Fact]
    public async Task Leaving_clears_team_records_and_activity_permissions()
    {
        var (teamId, activityId, candidateId) = await SetUpAsync();
        await RunAsync(s => s.LeaveTeamAsync("member", teamId));
        await AssertMemberGoneAsync(activityId, candidateId);
    }

    [Fact]
    public async Task Leaving_one_team_keeps_records_in_other_teams()
    {
        var (teamId, _, _) = await SetUpAsync();
        var otherTeamId = await _db.AddTeamAsync("member");
        var (_, ids) = await _db.AddActivityAsync("member", otherTeamId, "其他", new ActivityCandidateDateInput { Date = Day });
        var otherActivityId = await _db.QueryAsync(c => c.TeamActivities.Where(a => a.TeamId == otherTeamId).Select(a => a.ActivityId).SingleAsync());
        await _db.TeamAsync(s => s.RespondActivityAsync("member", otherActivityId, ids[0], ActivityResponseStatus.Join));
        await _db.TeamAsync(s => s.ConfirmActivityAsync("member", otherActivityId, ids[0]));

        await RunAsync(s => s.LeaveTeamAsync("member", teamId));

        await using var context = _db.CreateContext();
        Assert.Equal(otherTeamId, context.TeamMembers.Single(m => m.UserId == "member").TeamId);
        Assert.Equal(otherActivityId, context.ActivityResponses.Single(r => r.UserId == "member").ActivityId);
        Assert.Equal(otherActivityId, context.ActivityParticipants.Single(p => p.UserId == "member").ActivityId);
        Assert.Equal("member", context.TeamActivities.Single(a => a.ActivityId == otherActivityId).CreatedBy);
    }

    [Fact]
    public async Task Owner_cannot_leave_or_remove_self()
    {
        var (teamId, _, _) = await SetUpAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(s => s.LeaveTeamAsync("owner", teamId)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(s => s.RemoveMemberAsync("owner", teamId, "owner")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(s => s.LeaveTeamAsync("outsider", teamId)));
    }

    [Fact]
    public async Task Transfer_swaps_roles_and_requires_another_member()
    {
        var (teamId, _, _) = await SetUpAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(s => s.TransferTeamAsync("owner", teamId, "outsider")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(s => s.TransferTeamAsync("owner", teamId, "owner")));

        await RunAsync(s => s.TransferTeamAsync("owner", teamId, "member"));

        await using var context = _db.CreateContext();
        Assert.Equal("member", Assert.Single(context.Teams).OwnerUserId);
        Assert.Equal(TeamRole.Owner, context.TeamMembers.Single(m => m.UserId == "member").Role);
        Assert.Equal(TeamRole.Member, context.TeamMembers.Single(m => m.UserId == "owner").Role);
    }

    [Fact]
    public async Task Deleting_team_removes_its_data_but_not_other_teams_or_users()
    {
        var (teamId, _, _) = await SetUpAsync();
        var otherTeamId = await _db.AddTeamAsync("member");

        await RunAsync(s => s.DeleteTeamAsync("owner", teamId));

        await using var context = _db.CreateContext();
        Assert.Equal(otherTeamId, Assert.Single(context.Teams).TeamId);
        Assert.Equal(otherTeamId, Assert.Single(context.TeamMembers).TeamId);
        Assert.Empty(context.TeamActivities);
        Assert.Empty(context.ActivityResponses);
        Assert.Empty(context.ActivityParticipants);
        Assert.Equal(3, await context.Users.CountAsync());
    }

    private async Task<long> SetUpWithAdminAsync()
    {
        await _db.AddUsersAsync("owner", "admin", "admin2", "member");
        var teamId = await _db.AddTeamAsync("owner", "admin", "admin2", "member");
        await RunAsync(s => s.SetAdminAsync("owner", teamId, "admin", true));
        await RunAsync(s => s.SetAdminAsync("owner", teamId, "admin2", true));
        return teamId;
    }

    [Fact]
    public async Task Admin_can_manage_team_and_remove_members_but_not_owner_level_actions()
    {
        var teamId = await SetUpWithAdminAsync();

        Func<TeamSettingsService, Task>[] denied =
        [
            s => s.RemoveMemberAsync("admin", teamId, "admin2"),
            s => s.RemoveMemberAsync("admin", teamId, "owner"),
            s => s.SetAdminAsync("admin", teamId, "member", true),
            s => s.SetAdminAsync("admin", teamId, "admin2", false),
            s => s.TransferTeamAsync("admin", teamId, "admin"),
            s => s.DeleteTeamAsync("admin", teamId)
        ];
        foreach (var action in denied)
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => RunAsync(action));
        }
        Assert.Equal(4, await _db.QueryAsync(c => c.TeamMembers.CountAsync()));

        await RunAsync(s => s.UpdateTeamAsync("admin", teamId, "新名稱", null));
        await RunAsync(s => s.ResetInviteCodeAsync("admin", teamId));
        await RunAsync(s => s.RemoveMemberAsync("admin", teamId, "member"));
        Assert.Equal(3, await _db.QueryAsync(c => c.TeamMembers.CountAsync()));
    }

    [Fact]
    public async Task Admin_manages_all_activities_until_demoted()
    {
        var teamId = await SetUpWithAdminAsync();
        var (activityId, ids) = await _db.AddActivityAsync("member", teamId, "活動", new ActivityCandidateDateInput { Date = Day });

        Assert.True((await _db.TeamAsync(s => s.GetActivityDetailAsync(activityId, "admin"))).CanManage);
        await _db.TeamAsync(s => s.GetCandidatesForEditAsync("admin", activityId));
        await _db.TeamAsync(s => s.ConfirmActivityAsync("admin", activityId, ids[0]));

        await RunAsync(s => s.SetAdminAsync("owner", teamId, "admin", false));

        Assert.False((await _db.TeamAsync(s => s.GetActivityDetailAsync(activityId, "admin"))).CanManage);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _db.TeamAsync(s => s.CancelActivityAsync("admin", activityId)));
        await _db.TeamAsync(s => s.CancelActivityAsync("admin2", activityId));
    }

    [Fact]
    public async Task Owner_role_cannot_be_changed_but_admin_can_be_removed_or_become_owner()
    {
        var teamId = await SetUpWithAdminAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(s => s.SetAdminAsync("owner", teamId, "owner", false)));

        await RunAsync(s => s.RemoveMemberAsync("owner", teamId, "admin2"));
        await RunAsync(s => s.TransferTeamAsync("owner", teamId, "admin"));

        var roles = await _db.QueryAsync(c => c.TeamMembers.ToDictionaryAsync(m => m.UserId, m => m.Role));
        Assert.Equal(new() { ["owner"] = TeamRole.Member, ["admin"] = TeamRole.Owner, ["member"] = TeamRole.Member }, roles);
    }

    [Fact]
    public async Task Non_owner_cannot_manage_and_outsider_cannot_view()
    {
        var (teamId, _, _) = await SetUpAsync();
        Func<TeamSettingsService, Task>[] actions =
        [
            s => s.UpdateTeamAsync("member", teamId, "x", null),
            s => s.ResetInviteCodeAsync("member", teamId),
            s => s.RemoveMemberAsync("member", teamId, "owner"),
            s => s.SetAdminAsync("member", teamId, "member", true),
            s => s.TransferTeamAsync("member", teamId, "member"),
            s => s.DeleteTeamAsync("member", teamId),
            s => s.GetSettingsAsync("outsider", teamId)
        ];

        foreach (var action in actions)
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => RunAsync(action));
        }
    }
}
