using Microsoft.EntityFrameworkCore;
using TeamSchedule.Controllers;
using TeamSchedule.Models;
using TeamSchedule.Services;
using TeamSchedule.ViewModels;

namespace TeamSchedule.Tests;

public sealed class TeamServiceTests : IDisposable
{
    private static readonly DateTime Day = TaiwanTime.Today.AddDays(7);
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

    public static TheoryData<string> InvalidCandidates => ["empty", "past", "reversed", "sameTime", "endOnly", "tooMany"];

    [Theory]
    [MemberData(nameof(InvalidCandidates))]
    public async Task Creating_activity_rejects_invalid_candidates(string scenario)
    {
        var teamId = await SetUpTeamAsync();
        ActivityCandidateDateInput[] candidates = scenario switch
        {
            "empty" => [],
            "past" => [new() { Date = TaiwanTime.Today.AddDays(-1) }],
            "reversed" => [new() { Date = Day, StartTime = TimeSpan.FromHours(15), EndTime = TimeSpan.FromHours(14) }],
            "sameTime" => [new() { Date = Day, StartTime = TimeSpan.FromHours(14), EndTime = TimeSpan.FromHours(14) }],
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
    public async Task Suggestions_follow_personal_status_without_counting_as_votes()
    {
        var teamId = await SetUpTeamAsync();
        AvailabilityStatus?[] statuses = [AvailabilityStatus.Available, AvailabilityStatus.Busy, AvailabilityStatus.Maybe, null, AvailabilityStatus.Available];
        for (var i = 0; i < statuses.Length; i++)
        {
            var date = Day.AddDays(i);
            await _db.AvailabilityAsync(s => s.SetDateOverrideAsync("member", date, statuses[i]));
        }
        var (activityId, ids) = await _db.AddActivityAsync("owner", teamId, "活動",
            Enumerable.Range(0, 5).Select(i => new ActivityCandidateDateInput { Date = Day.AddDays(i) }).ToArray());
        await RespondAsync("member", activityId, ids[4], ActivityResponseStatus.Decline);

        var model = await _db.TeamAsync(s => s.GetActivityDetailAsync(activityId, "member"));

        Assert.Equal(
            [ActivityResponseStatus.Join, ActivityResponseStatus.Decline, ActivityResponseStatus.Maybe, null, null],
            model.CandidateDates.Select(c => c.SuggestedResponse));
        Assert.Equal(1, await _db.QueryAsync(c => c.ActivityResponses.CountAsync()));
    }

    [Fact]
    public async Task Suggestions_decline_only_slots_overlapping_a_confirmed_activity()
    {
        var teamId = await SetUpTeamAsync();
        await _db.AvailabilityAsync(s => s.SetDateOverrideAsync("member", Day, AvailabilityStatus.Available));
        var (confirmedId, confirmedIds) = await _db.AddActivityAsync("owner", teamId, "已定案", Afternoon);
        await RespondAsync("member", confirmedId, confirmedIds[0], ActivityResponseStatus.Join);
        await ConfirmAsync("owner", confirmedId, confirmedIds[0]);
        ActivityCandidateDateInput Slot(int from, int to) =>
            new() { Date = Day, StartTime = TimeSpan.FromHours(from), EndTime = TimeSpan.FromHours(to) };
        var (activityId, _) = await _db.AddActivityAsync("owner", teamId, "活動", AllDay, Slot(9, 12), Slot(16, 18), Slot(19, 21));

        var member = await _db.TeamAsync(s => s.GetActivityDetailAsync(activityId, "member"));
        var owner = await _db.TeamAsync(s => s.GetActivityDetailAsync(activityId, "owner"));

        Assert.Equal(
            [ActivityResponseStatus.Decline, ActivityResponseStatus.Join, ActivityResponseStatus.Decline, ActivityResponseStatus.Join],
            member.CandidateDates.Select(c => c.SuggestedResponse));
        Assert.All(member.CandidateDates, c => Assert.Equal("已定案", Assert.Single(c.MyActivities).Title));
        Assert.All(owner.CandidateDates, c => Assert.Empty(c.MyActivities));
    }

    [Fact]
    public async Task Suggestions_compare_overnight_slots_across_days()
    {
        var teamId = await SetUpTeamAsync();
        foreach (var offset in Enumerable.Range(0, 4))
        {
            await _db.AvailabilityAsync(s => s.SetDateOverrideAsync("member", Day.AddDays(offset), AvailabilityStatus.Available));
        }
        ActivityCandidateDateInput Slot(int day, int from, int to) =>
            new() { Date = Day.AddDays(day), StartTime = TimeSpan.FromHours(from), EndTime = TimeSpan.FromHours(to) };
        foreach (var slot in new[] { Slot(0, 22, 2), Slot(3, 1, 3) })
        {
            var (confirmedId, confirmedIds) = await _db.AddActivityAsync("owner", teamId, "已定案", slot);
            await RespondAsync("member", confirmedId, confirmedIds[0], ActivityResponseStatus.Join);
            await ConfirmAsync("owner", confirmedId, confirmedIds[0]);
        }
        var (activityId, _) = await _db.AddActivityAsync("owner", teamId, "活動",
            Slot(0, 18, 22), Slot(1, 1, 3), Slot(1, 9, 12), Slot(2, 20, 1), Slot(2, 22, 2));

        var model = await _db.TeamAsync(s => s.GetActivityDetailAsync(activityId, "member"));

        Assert.Equal(
            [ActivityResponseStatus.Join, ActivityResponseStatus.Decline, ActivityResponseStatus.Join, ActivityResponseStatus.Join, ActivityResponseStatus.Decline],
            model.CandidateDates.Select(c => c.SuggestedResponse));
        Assert.Equal("隔日01:00~隔日03:00", Assert.Single(model.CandidateDates[4].MyActivities).TimeTextOn(model.CandidateDates[4].CandidateDate));
    }

    [Fact]
    public async Task Bulk_response_keeps_existing_votes()
    {
        var teamId = await SetUpTeamAsync();
        var (activityId, ids) = await _db.AddActivityAsync("owner", teamId, "活動", AllDay, Afternoon);
        await RespondAsync("member", activityId, ids[0], ActivityResponseStatus.Decline);

        var count = await _db.TeamAsync(s => s.RespondUnansweredAsync("member", activityId,
            ids.ToDictionary(id => id, _ => ActivityResponseStatus.Join)));

        Assert.Equal(1, count);
        var votes = await _db.QueryAsync(c => c.ActivityResponses.ToDictionaryAsync(r => r.CandidateDateId, r => r.ResponseStatus));
        Assert.Equal(ActivityResponseStatus.Decline, votes[ids[0]]);
        Assert.Equal(ActivityResponseStatus.Join, votes[ids[1]]);
    }

    [Fact]
    public async Task Bulk_response_rejects_invalid_requests_without_saving()
    {
        var teamId = await SetUpTeamAsync();
        var (activityId, ids) = await _db.AddActivityAsync("owner", teamId, "一", AllDay);
        var (_, otherIds) = await _db.AddActivityAsync("owner", teamId, "二", AllDay);
        Task Submit(string userId, params (long Id, ActivityResponseStatus Status)[] votes) =>
            _db.TeamAsync(s => s.RespondUnansweredAsync(userId, activityId, votes.ToDictionary(v => v.Id, v => v.Status)));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Submit("member"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Submit("member", (ids[0], (ActivityResponseStatus)9)));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Submit("member", (ids[0], ActivityResponseStatus.Join), (otherIds[0], ActivityResponseStatus.Join)));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => Submit("outsider", (ids[0], ActivityResponseStatus.Join)));
        await ConfirmAsync("owner", activityId, ids[0]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Submit("member", (ids[0], ActivityResponseStatus.Join)));

        Assert.Equal(0, await _db.QueryAsync(c => c.ActivityResponses.CountAsync()));
    }

    [Fact]
    public async Task Title_and_description_can_be_edited_until_cancelled()
    {
        await _db.AddUsersAsync("owner", "creator", "member", "outsider");
        var teamId = await _db.AddTeamAsync("owner", "creator", "member");
        var (activityId, ids) = await _db.AddActivityAsync("creator", teamId, "春酒具餐", new ActivityCandidateDateInput { Date = TaiwanTime.Today.AddDays(7) });
        await RespondAsync("member", activityId, ids[0], ActivityResponseStatus.Join);
        Task<TeamActivity> LoadAsync() => _db.QueryAsync(c => c.TeamActivities.SingleAsync());

        await _db.TeamAsync(s => s.UpdateActivityAsync("creator", activityId, " 春酒聚餐 ", " 地點待定 "));
        Assert.Equal(("春酒聚餐", "地點待定"), ((await LoadAsync()).Title, (await LoadAsync()).Description));

        // 定案後仍可修改，結果與投票不變
        await ConfirmAsync("owner", activityId, ids[0]);
        await _db.TeamAsync(s => s.UpdateActivityAsync("owner", activityId, "春酒", " "));
        var activity = await LoadAsync();
        Assert.Equal(("春酒", null, ActivityStatus.Confirmed), (activity.Title, activity.Description, activity.Status));
        Assert.NotNull(activity.FinalDate);
        Assert.Equal(1, await _db.QueryAsync(c => c.ActivityResponses.CountAsync()));
        Assert.Equal(1, await _db.QueryAsync(c => c.ActivityParticipants.CountAsync()));
        Assert.Single(_db.Notifications.Created);
        Assert.Single(_db.Notifications.Confirmed);

        foreach (var userId in new[] { "member", "outsider" })
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _db.TeamAsync(s => s.GetActivityForEditAsync(userId, activityId)));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _db.TeamAsync(s => s.UpdateActivityAsync(userId, activityId, "竄改", null)));
        }

        await _db.TeamAsync(s => s.CancelActivityAsync("owner", activityId));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _db.TeamAsync(s => s.UpdateActivityAsync("owner", activityId, "竄改", null)));
        Assert.Equal("春酒", (await LoadAsync()).Title);
    }

    [Fact]
    public async Task Editing_candidates_keeps_votes_only_for_unchanged_slots()
    {
        var teamId = await SetUpTeamAsync();
        var nextDay = new ActivityCandidateDateInput { Date = Day.AddDays(1) };
        var (activityId, ids) = await _db.AddActivityAsync("member", teamId, "活動", AllDay, Afternoon, nextDay);
        foreach (var id in ids) await RespondAsync("owner", activityId, id, ActivityResponseStatus.Join);
        var movedAfternoon = Afternoon with { EndTime = TimeSpan.FromHours(18) };

        var result = await _db.TeamAsync(s => s.UpdateCandidatesAsync("owner", activityId, [AllDay, movedAfternoon, movedAfternoon]));

        Assert.Equal((1, 2), result);
        await using var context = _db.CreateContext();
        var candidates = await context.ActivityCandidateDates.Include(c => c.Responses).ToListAsync();
        Assert.Equal(2, candidates.Count);
        Assert.Single(candidates.Single(c => c.StartTime == null).Responses);
        Assert.Empty(candidates.Single(c => c.EndTime == movedAfternoon.EndTime).Responses);
        Assert.Equal(1, await context.ActivityResponses.CountAsync());
    }

    [Fact]
    public async Task Edit_form_text_round_trips_without_changes()
    {
        var teamId = await SetUpTeamAsync();
        var midnight = new ActivityCandidateDateInput { Date = Day, StartTime = TimeSpan.Zero, EndTime = TimeSpan.FromHours(2) };
        var overnight = new ActivityCandidateDateInput { Date = Day, StartTime = TimeSpan.FromHours(22), EndTime = TimeSpan.FromHours(2) };
        var startOnly = new ActivityCandidateDateInput { Date = Day, StartTime = TimeSpan.Zero };
        var (activityId, ids) = await _db.AddActivityAsync("owner", teamId, "活動", AllDay, midnight, startOnly, Afternoon, overnight);
        await RespondAsync("member", activityId, ids[0], ActivityResponseStatus.Join);

        var model = await _db.TeamAsync(s => s.GetCandidatesForEditAsync("owner", activityId));
        var parsed = model.CandidateDatesInput.Split('\n').Select(TeamController.ParseCandidateInput).ToList();

        Assert.Equal(($"{Day:yyyy-MM-dd}", 1), Assert.Single(model.VotedCandidates));
        Assert.Equal((0, 0), await _db.TeamAsync(s => s.UpdateCandidatesAsync("owner", activityId, parsed!)));
    }

    [Fact]
    public async Task Editing_allows_existing_past_dates_but_not_new_ones()
    {
        var teamId = await SetUpTeamAsync();
        var (activityId, _) = await _db.AddActivityAsync("owner", teamId, "活動", AllDay);
        var past = TaiwanTime.Today.AddDays(-1);
        await _db.QueryAsync(c => c.ActivityCandidateDates.ExecuteUpdateAsync(s => s.SetProperty(d => d.CandidateDate, past)));
        var pastSlot = new ActivityCandidateDateInput { Date = past };

        Assert.Equal((1, 0), await _db.TeamAsync(s => s.UpdateCandidatesAsync("owner", activityId, [pastSlot, AllDay])));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _db.TeamAsync(s =>
            s.UpdateCandidatesAsync("owner", activityId, [AllDay, new() { Date = past.AddDays(-1) }])));
    }

    [Fact]
    public async Task Editing_requires_permission_open_status_and_at_least_one_slot()
    {
        var teamId = await SetUpTeamAsync();
        var (activityId, ids) = await _db.AddActivityAsync("owner", teamId, "活動", AllDay);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _db.TeamAsync(s => s.UpdateCandidatesAsync("member", activityId, [Afternoon])));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _db.TeamAsync(s => s.GetCandidatesForEditAsync("member", activityId)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _db.TeamAsync(s => s.UpdateCandidatesAsync("owner", activityId, [])));
        await ConfirmAsync("owner", activityId, ids[0]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _db.TeamAsync(s => s.UpdateCandidatesAsync("owner", activityId, [Afternoon])));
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
