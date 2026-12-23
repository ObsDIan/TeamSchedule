using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TeamSchedule.Data;
using TeamSchedule.Models;
using TeamSchedule.Services;
using TeamSchedule.ViewModels;

namespace TeamSchedule.Tests;

/// <summary>每個測試各自使用獨立的 SQLite 記憶體資料庫。</summary>
public sealed class TestDatabase : IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");

    public FakeNotificationService Notifications { get; } = new();
    public ConnectionLoss ConnectionLoss { get; } = new();

    public TestDatabase()
    {
        _connection.Open();
        using var context = CreateContext();
        context.Database.EnsureCreated();
    }

    public ApplicationDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite(_connection, sqlite => sqlite.ExecutionStrategy(dependencies => new RetryOnConnectionLoss(dependencies)))
            .AddInterceptors(ConnectionLoss)
            .Options);

    /// <summary>以新的 DbContext 執行，模擬每個 HTTP 要求各自獨立的情況。</summary>
    public async Task<T> TeamAsync<T>(Func<TeamService, Task<T>> action)
    {
        await using var context = CreateContext();
        return await action(new TeamService(context, new AvailabilityService(context), Notifications));
    }

    public Task TeamAsync(Func<TeamService, Task> action) =>
        TeamAsync(async service => { await action(service); return true; });

    public async Task<T> AvailabilityAsync<T>(Func<AvailabilityService, Task<T>> action)
    {
        await using var context = CreateContext();
        return await action(new AvailabilityService(context));
    }

    public Task AvailabilityAsync(Func<AvailabilityService, Task> action) =>
        AvailabilityAsync(async service => { await action(service); return true; });

    public async Task<T> QueryAsync<T>(Func<ApplicationDbContext, Task<T>> query)
    {
        await using var context = CreateContext();
        return await query(context);
    }

    public async Task AddUsersAsync(params string[] userIds)
    {
        await using var context = CreateContext();
        context.Users.AddRange(userIds.Select(id => new ApplicationUser
        {
            Id = id,
            UserName = id,
            DisplayName = id
        }));
        await context.SaveChangesAsync();
    }

    /// <summary>建立團隊，第一位使用者為擁有者，其餘以邀請碼加入。</summary>
    public async Task<long> AddTeamAsync(string ownerId, params string[] memberIds)
    {
        var teamId = await TeamAsync(s => s.CreateTeamAsync(ownerId, "測試團隊", null));
        var code = await QueryAsync(c => c.Teams.Where(t => t.TeamId == teamId).Select(t => t.InviteCode).SingleAsync());
        foreach (var memberId in memberIds)
        {
            Assert.True(await TeamAsync(s => s.JoinTeamByInviteCodeAsync(memberId, code)));
        }
        return teamId;
    }

    public async Task<(long ActivityId, List<long> CandidateIds)> AddActivityAsync(
        string userId, long teamId, string title, params ActivityCandidateDateInput[] candidates)
    {
        var activityId = await TeamAsync(s => s.CreateActivityAsync(userId, teamId, title, null, candidates.ToList()));
        var candidateIds = await QueryAsync(c => c.ActivityCandidateDates
            .Where(d => d.ActivityId == activityId)
            .OrderBy(d => d.CandidateDateId)
            .Select(d => d.CandidateDateId)
            .ToListAsync());
        return (activityId, candidateIds);
    }

    /// <summary>讓指定資料表的新增一律失敗，用來驗證交易復原。</summary>
    public Task FailInsertsAsync(string table) =>
        ExecuteAsync($"CREATE TRIGGER fail_{table} BEFORE INSERT ON {table} BEGIN SELECT RAISE(ABORT, 'forced'); END;");

    public async Task ExecuteAsync(string sql)
    {
        await using var command = _connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    public void Dispose() => _connection.Dispose();
}

public sealed class FakeNotificationService : INotificationService
{
    public List<(long ActivityId, int RecipientCount)> Confirmed { get; } = [];
    public List<(long ActivityId, int RecipientCount)> Cancelled { get; } = [];
    public List<(string Title, string Creator, int CandidateCount, string[] RecipientIds)> Created { get; } = [];
    public List<string[]> Reminders { get; } = [];
    public bool FailReminders { get; set; }
    public ConcurrentQueue<(string? Email, string Token)> PasswordResets { get; } = [];
    public ConcurrentQueue<(string? Email, string Token)> EmailConfirmations { get; } = [];
    public ConcurrentQueue<(string? Email, string Token)> EmailChanges { get; } = [];

    public bool IsEmailConfigured { get; set; } = true;

    public Task SendPasswordResetAsync(ApplicationUser user, string token)
    {
        PasswordResets.Enqueue((user.Email, token));
        return Task.CompletedTask;
    }

    public Task SendEmailConfirmationAsync(ApplicationUser user, string token)
    {
        EmailConfirmations.Enqueue((user.Email, token));
        return Task.CompletedTask;
    }

    public Task SendEmailChangeAsync(ApplicationUser user, string newEmail, string token)
    {
        EmailChanges.Enqueue((newEmail, token));
        return Task.CompletedTask;
    }

    public Task SendActivityCreatedAsync(TeamActivity activity, string creatorName, IReadOnlyList<ApplicationUser> recipients)
    {
        Created.Add(($"{activity.Team?.TeamName}/{activity.Title}", creatorName, activity.CandidateDates.Count, Ids(recipients)));
        return Task.CompletedTask;
    }

    public Task<bool> SendVoteReminderAsync(TeamActivity activity, IReadOnlyList<ApplicationUser> recipients)
    {
        if (!FailReminders) Reminders.Add(Ids(recipients));
        return Task.FromResult(!FailReminders);
    }

    private static string[] Ids(IReadOnlyList<ApplicationUser> users) => users.Select(u => u.Id).Order().ToArray();

    public Task SendActivityConfirmedAsync(TeamActivity activity, IReadOnlyList<ApplicationUser> recipients)
    {
        Confirmed.Add((activity.ActivityId, recipients.Count));
        return Task.CompletedTask;
    }

    public Task SendActivityCancelledAsync(TeamActivity activity, IReadOnlyList<ApplicationUser> recipients)
    {
        Cancelled.Add((activity.ActivityId, recipients.Count));
        return Task.CompletedTask;
    }
}
