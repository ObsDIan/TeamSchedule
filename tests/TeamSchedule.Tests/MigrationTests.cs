using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using TeamSchedule.Models;

namespace TeamSchedule.Tests;

public class MigrationTests
{
    /// <summary>修改 Model 後忘記新增 migration 時會失敗；只比對結構，不需要連線。</summary>
    [Fact]
    public void Migrations_match_the_model()
    {
        using var context = SqlServerDatabase.CreateContext("Server=unused");

        Assert.False(context.Database.HasPendingModelChanges());
    }

    [SqlServerFact]
    public async Task Upgrading_from_the_first_schema_keeps_existing_data()
    {
        await using var database = new SqlServerDatabase();
        await using (var context = database.CreateContext())
        {
            await context.GetService<IMigrator>().MigrateAsync("20260804055855_InitialTeamScheduleSchema");
            await context.Database.ExecuteSqlRawAsync("""
                INSERT AspNetUsers (Id, UserName, EmailConfirmed, PhoneNumberConfirmed, TwoFactorEnabled, LockoutEnabled, AccessFailedCount, CreatedAt, DisplayName, Status)
                VALUES ('u', 'u', 0, 0, 0, 1, 0, '2026-08-05', N'舊使用者', 1);
                INSERT Teams (TeamName, OwnerUserId, InviteCode, Status, CreatedAt) VALUES (N'舊團隊', 'u', 'ABC123', 1, '2026-08-05');
                INSERT TeamMembers (TeamId, UserId, Role, JoinedAt) VALUES (1, 'u', 1, '2026-08-05');
                INSERT TeamActivities (TeamId, Title, FinalDate, Status, CreatedBy, CreatedAt) VALUES (1, N'舊活動', '2026-08-20', 2, 'u', '2026-08-05');
                INSERT ActivityCandidateDates (ActivityId, CandidateDate) VALUES (1, '2026-08-20'), (1, '2026-08-21');
                INSERT ActivityResponses (ActivityId, CandidateDateId, UserId, ResponseStatus, UpdatedAt) VALUES (1, 1, 'u', 1, '2026-08-05');
                """);

            await context.Database.MigrateAsync();
            Assert.Empty(await context.Database.GetPendingMigrationsAsync());
        }

        await using var upgraded = database.CreateContext();
        var user = await upgraded.Users.SingleAsync();
        Assert.Equal(("舊使用者", (AvailabilityStatus?)null), (user.DisplayName, user.HolidayAvailabilityStatus));
        Assert.True(user.EmailConfirmed);
        Assert.Equal(TeamRole.Owner, (await upgraded.TeamMembers.SingleAsync()).Role);
        var activity = await upgraded.TeamActivities.Include(a => a.CandidateDates).Include(a => a.Responses).SingleAsync();
        Assert.Equal(("舊活動", new DateTime(2026, 8, 20), (TimeSpan?)null), (activity.Title, activity.FinalDate, activity.FinalStartTime));
        Assert.Equal(2, activity.CandidateDates.Count);
        Assert.All(activity.CandidateDates, c => Assert.Null(c.StartTime));
        Assert.Single(activity.Responses);
    }
}
