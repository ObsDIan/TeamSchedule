using Microsoft.EntityFrameworkCore;
using TeamSchedule.Models;
using TeamSchedule.ViewModels;

namespace TeamSchedule.Tests;

public sealed class TeamServiceTests : IDisposable
{
    private static readonly DateTime Day = DateTime.Today.AddDays(7);
    private static readonly ActivityCandidateDateInput AllDay = new() { Date = Day };
    private static readonly ActivityCandidateDateInput Afternoon = new()
    {
        Date = Day,
        StartTime = TimeSpan.FromHours(14),
        EndTime = TimeSpan.FromHours(17)
    };

    private readonly TestDatabase _db = new();

    public void Dispose() => _db.Dispose();

    private Task RespondAsync(string userId, long activityId, long candidateId, ActivityResponseStatus status) =>
        _db.TeamAsync(s => s.RespondActivityAsync(userId, activityId, candidateId, status));

    private Task ConfirmAsync(string userId, long activityId, long candidateId) =>
        _db.TeamAsync(s => s.ConfirmActivityAsync(userId, activityId, candidateId));

    private Task<TeamActivity> LoadAsync(long activityId) =>
        _db.QueryAsync(c => c.TeamActivities.Include(a => a.Participants).SingleAsync(a => a.ActivityId == activityId));

    private async Task<long> SetUpTeamAsync()
    {
        await _db.AddUsersAsync("owner", "member", "outsider");
        return await _db.AddTeamAsync("owner", "member");
    }

    [Fact]
    public async Task Creating_team_adds_owner_and_valid_invite_code()
    {
        await _db.AddUsersAsync("owner");
        var teamId = await _db.AddTeamAsync("owner");

        var team = await _db.QueryAsync(c => c.Teams.Include(t => t.Members).SingleAsync(t => t.TeamId == teamId));

        Assert.Matches("^[A-Z0-9]{6}$", team.InviteCode);
        var member = Assert.Single(team.Members);
        Assert.Equal(("owner", TeamRole.Owner), (member.UserId, member.Role));
    }

    [Fact]
    public async Task Joining_normalizes_code_and_does_not_duplicate_member()
    {
        var teamId = await SetUpTeamAsync();
        var code = await _db.QueryAsync(c => c.Teams.Select(t => t.InviteCode).SingleAsync());

        Assert.True(await _db.TeamAsync(s => s.JoinTeamByInviteCodeAsync("member", $" {code.ToLowerInvariant()} ")));
        Assert.False(await _db.TeamAsync(s => s.JoinTeamByInviteCodeAsync("outsider", "invalid")));

        Assert.Equal(2, await _db.QueryAsync(c => c.TeamMembers.CountAsync(m => m.TeamId == teamId)));
    }

    [Fact]
    public async Task Failed_team_creation_leaves_no_team()
    {
        await _db.AddUsersAsync("owner");
        await _db.FailInsertsAsync("TeamMembers");

        await Assert.ThrowsAsync<DbUpdateException>(() => _db.AddTeamAsync("owner"));

        Assert.Equal(0, await _db.QueryAsync(c => c.Teams.CountAsync()));
    }

    [Fact]
    public async Task Failed_activity_creation_leaves_no_activity()
    {
        var teamId = await SetUpTeamAsync();
        await _db.FailInsertsAsync("ActivityCandidateDates");

        await Assert.ThrowsAsync<DbUpdateException>(() => _db.AddActivityAsync("owner", teamId, "活動", AllDay));

        Assert.Equal(0, await _db.QueryAsync(c => c.TeamActivities.CountAsync()));
    }

    [Fact]
    public async Task Creating_activity_removes_duplicates_but_keeps_midnight_separate_from_all_day()
    {
        var teamId = await SetUpTeamAsync();
        var midnight = new ActivityCandidateDateInput { Date = Day, StartTime = TimeSpan.Zero };

        var (_, ids) = await _db.AddActivityAsync("owner", teamId, "活動", AllDay, AllDay, midnight, Afternoon);

        Assert.Equal(3, ids.Count);
    }

    public static TheoryData<string> InvalidCandidates => ["empty", "past", "reversed", "endOnly", "tooMany"];

    [Theory]
    [MemberData(nameof(InvalidCandidates))]
    public async Task Creating_activity_rejects_invalid_candidates(string scenario)
    {
        var teamId = await SetUpTeamAsync();
        ActivityCandidateDateInput[] candidates = scenario switch
        {
            "empty" => [],
            "past" => [new() { Date = DateTime.Today.AddDays(-1) }],
            "reversed" => [new() { Date = Day, StartTime = TimeSpan.FromHours(15), EndTime = TimeSpan.FromHours(14) }],
            "endOnly" => [new() { Date = Day, EndTime = TimeSpan.FromHours(14) }],
            _ => Enumerable.Range(0, 31).Select(i => new ActivityCandidateDateInput { Date = Day.AddDays(i) }).ToArray()
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _db.AddActivityAsync("owner", teamId, "活動", candidates));
    }

    [Fact]
    public async Task Outsider_cannot_create_view_or_respond()
    {
        var teamId = await SetUpTeamAsync();
        var (activityId, ids) = await _db.AddActivityAsync("owner", teamId, "活動", AllDay);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _db.AddActivityAsync("outsider", teamId, "x", AllDay));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _db.TeamAsync(s => s.GetTeamDetailAsync(teamId, "outsider", null, null)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _db.TeamAsync(s => s.GetActivityDetailAsync(activityId, "outsider")));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => RespondAsync("outsider", activityId, ids[0], ActivityResponseStatus.Join));
    }

    [Fact]
    public async Task Responding_again_updates_existing_vote()
    {
        var teamId = await SetUpTeamAsync();
        var (activityId, ids) = await _db.AddActivityAsync("owner", teamId, "活動", AllDay);

        await RespondAsync("member", activityId, ids[0], ActivityResponseStatus.Join);
        await RespondAsync("member", activityId, ids[0], ActivityResponseStatus.Decline);

        var response = await _db.QueryAsync(c => c.ActivityResponses.SingleAsync());
        Assert.Equal(ActivityResponseStatus.Decline, response.ResponseStatus);
    }

    [Fact]
    public async Task Responding_rejects_candidate_from_another_activity()
    {
        var teamId = await SetUpTeamAsync();
        var (first, _) = await _db.AddActivityAsync("owner", teamId, "一", AllDay);
        var (_, otherIds) = await _db.AddActivityAsync("owner", teamId, "二", AllDay);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RespondAsync("member", first, otherIds[0], ActivityResponseStatus.Join));
    }

    [Fact]
    public async Task Confirming_copies_time_adds_only_joined_members_and_notifies_team()
    {
        var teamId = await SetUpTeamAsync();
        var (activityId, ids) = await _db.AddActivityAsync("owner", teamId, "活動", Afternoon);
        await RespondAsync("owner", activityId, ids[0], ActivityResponseStatus.Maybe);
        await RespondAsync("member", activityId, ids[0], ActivityResponseStatus.Join);

        await ConfirmAsync("owner", activityId, ids[0]);

        var activity = await LoadAsync(activityId);
        Assert.Equal(ActivityStatus.Confirmed, activity.Status);
        Assert.Equal((Day, Afternoon.StartTime, Afternoon.EndTime),
            (activity.FinalDate, activity.FinalStartTime, activity.FinalEndTime));
        Assert.Equal("member", Assert.Single(activity.Participants).UserId);
        Assert.Equal((activityId, 2), Assert.Single(_db.Notifications.Confirmed));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RespondAsync("owner", activityId, ids[0], ActivityResponseStatus.Join));
    }

    [Fact]
    public async Task Reconfirming_another_date_replaces_participants()
    {
        var teamId = await SetUpTeamAsync();
        var (activityId, ids) = await _db.AddActivityAsync("owner", teamId, "活動",
            AllDay, new ActivityCandidateDateInput { Date = Day.AddDays(1) });
        await RespondAsync("owner", activityId, ids[0], ActivityResponseStatus.Join);
        await RespondAsync("owner", activityId, ids[1], ActivityResponseStatus.Join);
        await RespondAsync("member", activityId, ids[1], ActivityResponseStatus.Join);

        await ConfirmAsync("owner", activityId, ids[0]);
        await ConfirmAsync("owner", activityId, ids[1]);

        var activity = await LoadAsync(activityId);
        Assert.Equal(Day.AddDays(1), activity.FinalDate);
        Assert.Equal(["member", "owner"], activity.Participants.Select(p => p.UserId).Order());
    }

    [Fact]
    public async Task Failed_reconfirm_keeps_previous_result_and_does_not_notify()
    {
        var teamId = await SetUpTeamAsync();
        var (activityId, ids) = await _db.AddActivityAsync("owner", teamId, "活動",
            AllDay, new ActivityCandidateDateInput { Date = Day.AddDays(1) });
        await RespondAsync("owner", activityId, ids[0], ActivityResponseStatus.Join);
        await RespondAsync("member", activityId, ids[1], ActivityResponseStatus.Join);
        await ConfirmAsync("owner", activityId, ids[0]);
        await _db.FailInsertsAsync("ActivityParticipants");

        await Assert.ThrowsAsync<DbUpdateException>(() => ConfirmAsync("owner", activityId, ids[1]));

        var activity = await LoadAsync(activityId);
        Assert.Equal(Day, activity.FinalDate);
        Assert.Equal("owner", Assert.Single(activity.Participants).UserId);
        Assert.Single(_db.Notifications.Confirmed);
    }

    [Fact]
    public async Task Only_creator_or_team_owner_can_confirm_or_cancel()
    {
        var teamId = await SetUpTeamAsync();
        var (ownerActivity, ownerIds) = await _db.AddActivityAsync("owner", teamId, "一", AllDay);
        var (memberActivity, memberIds) = await _db.AddActivityAsync("member", teamId, "二", AllDay);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => ConfirmAsync("member", ownerActivity, ownerIds[0]));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _db.TeamAsync(s => s.CancelActivityAsync("member", ownerActivity)));

        await ConfirmAsync("member", memberActivity, memberIds[0]);
        await _db.TeamAsync(s => s.CancelActivityAsync("owner", memberActivity));
    }

    [Fact]
    public async Task Cancelling_frees_the_date_notifies_and_blocks_confirm()
    {
        var teamId = await SetUpTeamAsync();
        var (activityId, ids) = await _db.AddActivityAsync("owner", teamId, "活動", AllDay);
        await RespondAsync("member", activityId, ids[0], ActivityResponseStatus.Join);
        await ConfirmAsync("owner", activityId, ids[0]);
        Assert.Equal(AvailabilityStatus.Busy, await _db.AvailabilityAsync(s => s.GetFinalStatusAsync("member", Day)));

        await _db.TeamAsync(s => s.CancelActivityAsync("owner", activityId));

        Assert.Null(await _db.AvailabilityAsync(s => s.GetFinalStatusAsync("member", Day)));
        Assert.Equal((activityId, 2), Assert.Single(_db.Notifications.Cancelled));
        await Assert.ThrowsAsync<InvalidOperationException>(() => ConfirmAsync("owner", activityId, ids[0]));
    }
}
