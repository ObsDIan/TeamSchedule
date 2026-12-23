using Microsoft.EntityFrameworkCore;
using TeamSchedule.Data;
using TeamSchedule.Models;
using TeamSchedule.ViewModels;

namespace TeamSchedule.Services;

public class AccountDeletionService(
    ApplicationDbContext context,
    ILogger<AccountDeletionService> logger) : IAccountDeletionService
{
    public async Task<AccountDeletionBlockers> GetBlockersAsync(string userId)
    {
        var ownedTeams = await context.Teams
            .AsNoTracking()
            .Where(t => t.OwnerUserId == userId)
            .OrderBy(t => t.TeamId)
            .Select(t => new OwnedTeamItem(
                t.TeamId,
                t.TeamName,
                t.Activities.Count,
                t.Members
                    .Where(m => m.UserId != userId)
                    .OrderBy(m => m.TeamMemberId)
                    .Select(m => new TeamSuccessorItem(m.UserId, m.User!.DisplayName))
                    .ToList()))
            .ToListAsync();

        // 自己擁有的團隊會連同活動一起處理，這裡只列出其他人團隊中的活動
        var createdActivities = await context.TeamActivities
            .AsNoTracking()
            .Where(a => a.CreatedBy == userId && a.Team!.OwnerUserId != userId)
            .OrderBy(a => a.ActivityId)
            .Select(a => new CreatedActivityItem(a.Title, a.Team!.TeamName))
            .ToListAsync();

        return new AccountDeletionBlockers(ownedTeams, createdActivities);
    }

    public async Task TransferTeamAsync(string ownerUserId, long teamId, string newOwnerUserId)
    {
        var team = await context.Teams
            .Include(t => t.Members)
            .FirstOrDefaultAsync(t => t.TeamId == teamId && t.OwnerUserId == ownerUserId)
            ?? throw new UnauthorizedAccessException("您不是該團隊的擁有者。");

        var newOwner = team.Members.FirstOrDefault(m => m.UserId == newOwnerUserId && m.UserId != ownerUserId)
            ?? throw new InvalidOperationException("請選擇團隊中的其他成員。");

        team.OwnerUserId = newOwnerUserId;
        newOwner.Role = TeamRole.Owner;
        foreach (var member in team.Members.Where(m => m.UserId == ownerUserId))
        {
            member.Role = TeamRole.Member;
        }

        await context.SaveChangesAsync();
    }

    public async Task DeleteTeamAsync(string ownerUserId, long teamId)
    {
        if (!await context.Teams.AnyAsync(t => t.TeamId == teamId && t.OwnerUserId == ownerUserId))
        {
            throw new UnauthorizedAccessException("您不是該團隊的擁有者。");
        }

        await using var transaction = await context.Database.BeginTransactionAsync();

        // 投票對活動的外鍵不會連帶刪除，需先移除；其餘資料由資料庫連帶刪除
        await context.ActivityResponses.Where(r => r.Activity!.TeamId == teamId).ExecuteDeleteAsync();
        await context.Teams.Where(t => t.TeamId == teamId).ExecuteDeleteAsync();

        await transaction.CommitAsync();
    }

    public async Task TransferCreatedActivitiesAsync(string userId)
    {
        var activities = await context.TeamActivities
            .Include(a => a.Team)
            .Where(a => a.CreatedBy == userId && a.Team!.OwnerUserId != userId)
            .ToListAsync();

        foreach (var activity in activities)
        {
            activity.CreatedBy = activity.Team!.OwnerUserId;
        }

        await context.SaveChangesAsync();
    }

    public async Task<bool> DeleteAccountAsync(string userId)
    {
        if ((await GetBlockersAsync(userId)).Any) return false;

        var user = await context.Users.FirstOrDefaultAsync(u => u.Id == userId);
        if (user == null) return false;

        await using var transaction = await context.Database.BeginTransactionAsync();
        try
        {
            await context.ActivityParticipants.Where(p => p.UserId == userId).ExecuteDeleteAsync();
            await context.ActivityResponses.Where(r => r.UserId == userId).ExecuteDeleteAsync();
            await context.TeamMembers.Where(m => m.UserId == userId).ExecuteDeleteAsync();

            // 每週預設、單日覆寫與 Identity 資料由資料庫連帶刪除
            context.Users.Remove(user);
            await context.SaveChangesAsync();
            await transaction.CommitAsync();
            return true;
        }
        catch (DbUpdateException ex)
        {
            // 例如檢查後又在其他分頁建立了團隊，外鍵會阻擋刪除，交易則全數復原
            logger.LogWarning(ex, "刪除帳號失敗，已復原所有變更。");
            return false;
        }
    }
}
