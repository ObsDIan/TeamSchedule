using Microsoft.EntityFrameworkCore;
using TeamSchedule.Data;
using TeamSchedule.Models;
using TeamSchedule.ViewModels;

namespace TeamSchedule.Services;

public class TeamSettingsService(ApplicationDbContext context) : ITeamSettingsService
{
    public async Task<TeamSettingsViewModel> GetSettingsAsync(string userId, long teamId)
    {
        var team = await context.Teams
            .AsNoTracking()
            .Include(t => t.Members)
            .ThenInclude(m => m.User)
            .FirstOrDefaultAsync(t => t.TeamId == teamId && t.Members.Any(m => m.UserId == userId))
            ?? throw new UnauthorizedAccessException("您不是該團隊的成員。");

        return new TeamSettingsViewModel
        {
            TeamId = team.TeamId,
            TeamName = team.TeamName,
            InviteCode = team.InviteCode,
            MyRole = team.Members.Single(m => m.UserId == userId).Role,
            Input = new CreateTeamViewModel { TeamName = team.TeamName, Description = team.Description },
            OtherMembers = team.Members
                .Where(m => m.UserId != userId)
                .OrderBy(m => m.JoinedAt)
                .Select(m => new TeamMemberItemViewModel
                {
                    UserId = m.UserId,
                    DisplayName = m.User?.DisplayName ?? "成員",
                    Email = m.User?.Email ?? "",
                    Role = m.Role,
                    JoinedAt = m.JoinedAt
                })
                .ToList()
        };
    }

    public async Task UpdateTeamAsync(string userId, long teamId, string teamName, string? description)
    {
        var team = await GetManagedTeamAsync(userId, teamId);
        team.TeamName = teamName.Trim();
        team.Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        await context.SaveChangesAsync();
    }

    public async Task ResetInviteCodeAsync(string userId, long teamId)
    {
        var team = await GetManagedTeamAsync(userId, teamId);
        team.InviteCode = await InviteCodeGenerator.GenerateUniqueAsync(context);
        await context.SaveChangesAsync();
    }

    public async Task RemoveMemberAsync(string userId, long teamId, string memberUserId)
    {
        var team = await GetManagedTeamAsync(userId, teamId);
        if (memberUserId == userId)
        {
            throw new InvalidOperationException("無法移除自己，請改用離開團隊。");
        }

        var member = await FindMemberAsync(teamId, memberUserId);
        if (member.Role != TeamRole.Member && team.OwnerUserId != userId)
        {
            throw new UnauthorizedAccessException("只有擁有者可以移除管理員。");
        }

        await RemoveMembershipAsync(team.OwnerUserId, teamId, memberUserId);
    }

    public async Task SetAdminAsync(string ownerUserId, long teamId, string memberUserId, bool isAdmin)
    {
        await GetOwnedTeamAsync(ownerUserId, teamId);

        var member = await FindMemberAsync(teamId, memberUserId);
        if (member.Role == TeamRole.Owner)
        {
            throw new InvalidOperationException("無法變更擁有者的角色，請改用轉移團隊。");
        }

        member.Role = isAdmin ? TeamRole.Admin : TeamRole.Member;
        await context.SaveChangesAsync();
    }

    public async Task LeaveTeamAsync(string userId, long teamId)
    {
        var ownerUserId = await context.Teams
            .Where(t => t.TeamId == teamId)
            .Select(t => t.OwnerUserId)
            .FirstOrDefaultAsync()
            ?? throw new InvalidOperationException("找不到該團隊。");

        if (ownerUserId == userId)
        {
            throw new InvalidOperationException("擁有者無法直接離開，請先轉移或刪除團隊。");
        }

        await RemoveMembershipAsync(ownerUserId, teamId, userId);
    }

    public async Task TransferTeamAsync(string ownerUserId, long teamId, string newOwnerUserId)
    {
        var team = await GetOwnedTeamAsync(ownerUserId, teamId);
        var members = await context.TeamMembers.Where(m => m.TeamId == teamId).ToListAsync();

        var newOwner = members.FirstOrDefault(m => m.UserId == newOwnerUserId && m.UserId != ownerUserId)
            ?? throw new InvalidOperationException("請選擇團隊中的其他成員。");

        team.OwnerUserId = newOwnerUserId;
        newOwner.Role = TeamRole.Owner;
        foreach (var member in members.Where(m => m.UserId == ownerUserId))
        {
            member.Role = TeamRole.Member;
        }

        await context.SaveChangesAsync();
    }

    public async Task DeleteTeamAsync(string ownerUserId, long teamId)
    {
        await GetOwnedTeamAsync(ownerUserId, teamId);

        await using var transaction = await context.Database.BeginTransactionAsync();

        // 投票對活動的外鍵不會連帶刪除，需先移除；其餘資料由資料庫連帶刪除
        await context.ActivityResponses.Where(r => r.Activity!.TeamId == teamId).ExecuteDeleteAsync();
        await context.Teams.Where(t => t.TeamId == teamId).ExecuteDeleteAsync();

        await transaction.CommitAsync();
    }

    private async Task<Team> GetOwnedTeamAsync(string ownerUserId, long teamId) =>
        await context.Teams.FirstOrDefaultAsync(t => t.TeamId == teamId && t.OwnerUserId == ownerUserId)
        ?? throw new UnauthorizedAccessException("您不是該團隊的擁有者。");

    private async Task<Team> GetManagedTeamAsync(string userId, long teamId) =>
        await context.Teams.FirstOrDefaultAsync(t => t.TeamId == teamId && t.Members.Any(m =>
            m.UserId == userId && (m.Role == TeamRole.Owner || m.Role == TeamRole.Admin)))
        ?? throw new UnauthorizedAccessException("您沒有管理該團隊的權限。");

    private async Task<TeamMember> FindMemberAsync(long teamId, string memberUserId) =>
        await context.TeamMembers.FirstOrDefaultAsync(m => m.TeamId == teamId && m.UserId == memberUserId)
        ?? throw new InvalidOperationException("找不到該成員。");

    private async Task RemoveMembershipAsync(string ownerUserId, long teamId, string memberUserId)
    {
        await using var transaction = await context.Database.BeginTransactionAsync();

        var removed = await context.TeamMembers
            .Where(m => m.TeamId == teamId && m.UserId == memberUserId)
            .ExecuteDeleteAsync();
        if (removed == 0) throw new InvalidOperationException("找不到該成員。");

        // 清除投票與參加紀錄，避免票數不符或日期仍被占用
        await context.ActivityResponses
            .Where(r => r.UserId == memberUserId && r.Activity!.TeamId == teamId)
            .ExecuteDeleteAsync();
        await context.ActivityParticipants
            .Where(p => p.UserId == memberUserId && p.Activity!.TeamId == teamId)
            .ExecuteDeleteAsync();

        // 活動建立者擁有定案與取消權限，離開後改由團隊擁有者接手
        await context.TeamActivities
            .Where(a => a.TeamId == teamId && a.CreatedBy == memberUserId)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.CreatedBy, ownerUserId));

        await transaction.CommitAsync();
    }
}
