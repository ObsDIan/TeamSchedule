namespace TeamSchedule.ViewModels;

/// <summary>刪除帳號前必須先處理的項目。</summary>
public record AccountDeletionBlockers(
    IReadOnlyList<OwnedTeamItem> OwnedTeams,
    IReadOnlyList<CreatedActivityItem> CreatedActivities)
{
    public bool Any => OwnedTeams.Count > 0 || CreatedActivities.Count > 0;
}

public record OwnedTeamItem(long TeamId, string TeamName, int ActivityCount, IReadOnlyList<TeamSuccessorItem> OtherMembers);

public record TeamSuccessorItem(string UserId, string DisplayName);

public record CreatedActivityItem(string Title, string TeamName);
