using Microsoft.EntityFrameworkCore;
using TeamSchedule.Models;
using TeamSchedule.Services;
using TeamSchedule.ViewModels;

namespace TeamSchedule.Tests;

public sealed class VoteReminderTests : IDisposable
{
    private static readonly ActivityCandidateDateInput First = new() { Date = TaiwanTime.Today.AddDays(7) };
    private static readonly ActivityCandidateDateInput Second = new() { Date = TaiwanTime.Today.AddDays(8) };

    private readonly TestDatabase _db = new();

    public void Dispose() => _db.Dispose();

    private async Task<(long ActivityId, List<long> Slots)> SetUpAsync()
    {
        await _db.AddUsersAsync("owner", "creator", "a", "b", "outsider");
        var teamId = await _db.AddTeamAsync("owner", "creator", "a", "b");
        return await _db.AddActivityAsync("creator", teamId, "聚會", First, Second);
    }

    private Task VoteAsync(string userId, long activityId, params long[] slots) => _db.TeamAsync(s =>
        s.RespondUnansweredAsync(userId, activityId, slots.ToDictionary(id => id, _ => ActivityResponseStatus.Join)));

    private Task<int> RemindAsync(string userId, long activityId) => _db.TeamAsync(s => s.RemindVotersAsync(userId, activityId));

    private Task<DateTime?> LastRemindedAsync() => _db.QueryAsync(c => c.TeamActivities.Select(a => a.LastRemindedAt).SingleAsync());

    [Fact]
    public async Task New_activity_notifies_everyone_except_its_creator()
    {
        await SetUpAsync();

        var (title, creator, candidates, recipients) = Assert.Single(_db.Notifications.Created);
        Assert.Equal(("測試團隊/聚會", "creator", 2), (title, creator, candidates));
        Assert.Equal(["a", "b", "owner"], recipients);
    }

    [Fact]
    public async Task Rejected_activity_and_single_member_team_send_nothing()
    {
        await _db.AddUsersAsync("owner");
        var teamId = await _db.AddTeamAsync("owner");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _db.AddActivityAsync("owner", teamId, "過去", new ActivityCandidateDateInput { Date = TaiwanTime.Today.AddDays(-1) }));
        await _db.AddActivityAsync("owner", teamId, "一個人", First);

        Assert.Empty(_db.Notifications.Created);
    }

    [Fact]
    public async Task Reminder_goes_only_to_others_with_unanswered_slots()
    {
        var (activityId, slots) = await SetUpAsync();
        await VoteAsync("a", activityId, [.. slots]);
        await VoteAsync("b", activityId, slots[0]);

        // 管理者自己也還沒投票，但不需要寄給自己
        Assert.Equal(["b", "creator"], (await DetailAsync("owner", activityId)).PendingVoters.Order());
        Assert.Equal(2, await RemindAsync("owner", activityId));
        Assert.Equal(["b", "creator"], Assert.Single(_db.Notifications.Reminders));
    }

    [Fact]
    public async Task Expired_slots_do_not_need_a_vote()
    {
        var (activityId, slots) = await SetUpAsync();
        foreach (var user in new[] { "owner", "a", "b" }) await VoteAsync(user, activityId, slots[1]);
        await _db.QueryAsync(c => c.ActivityCandidateDates.Where(d => d.CandidateDateId == slots[0])
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.CandidateDate, TaiwanTime.Today.AddDays(-1))));

        Assert.Empty((await DetailAsync("creator", activityId)).PendingVoters);
        await Assert.ThrowsAsync<InvalidOperationException>(() => RemindAsync("creator", activityId));
        Assert.Empty(_db.Notifications.Reminders);
        Assert.Null(await LastRemindedAsync());
    }

    [Fact]
    public async Task Reminder_is_limited_to_once_per_interval()
    {
        var (activityId, _) = await SetUpAsync();
        Assert.Null((await DetailAsync("creator", activityId)).NextReminderAt);
        await RemindAsync("creator", activityId);

        await Assert.ThrowsAsync<InvalidOperationException>(() => RemindAsync("owner", activityId));
        Assert.Single(_db.Notifications.Reminders);
        Assert.NotNull((await DetailAsync("creator", activityId)).NextReminderAt);

        var expired = DateTime.UtcNow - TeamService.ReminderInterval;
        await _db.QueryAsync(c => c.TeamActivities.ExecuteUpdateAsync(s => s.SetProperty(a => a.LastRemindedAt, expired)));
        Assert.Null((await DetailAsync("creator", activityId)).NextReminderAt);
        await RemindAsync("owner", activityId);
        Assert.Equal(2, _db.Notifications.Reminders.Count);
    }

    [Fact]
    public async Task Failed_reminder_can_be_retried_immediately()
    {
        var (activityId, _) = await SetUpAsync();
        _db.Notifications.FailReminders = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => RemindAsync("creator", activityId));
        Assert.Null(await LastRemindedAsync());

        _db.Notifications.FailReminders = false;
        Assert.Equal(3, await RemindAsync("creator", activityId));
    }

    [Fact]
    public async Task Only_managers_can_remind_and_only_while_voting()
    {
        var (activityId, slots) = await SetUpAsync();

        Assert.Empty((await DetailAsync("a", activityId)).PendingVoters);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => RemindAsync("a", activityId));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => RemindAsync("outsider", activityId));

        await _db.TeamAsync(s => s.ConfirmActivityAsync("creator", activityId, slots[0]));
        Assert.Empty((await DetailAsync("creator", activityId)).PendingVoters);
        await Assert.ThrowsAsync<InvalidOperationException>(() => RemindAsync("creator", activityId));
        Assert.Empty(_db.Notifications.Reminders);
    }

    [Fact]
    public async Task Reminder_is_unavailable_without_mail_settings()
    {
        var (activityId, _) = await SetUpAsync();
        _db.Notifications.IsEmailConfigured = false;

        Assert.Empty((await DetailAsync("creator", activityId)).PendingVoters);
        await Assert.ThrowsAsync<InvalidOperationException>(() => RemindAsync("creator", activityId));
        Assert.Null(await LastRemindedAsync());
    }

    private Task<ActivityDetailViewModel> DetailAsync(string userId, long activityId) =>
        _db.TeamAsync(s => s.GetActivityDetailAsync(activityId, userId));
}
