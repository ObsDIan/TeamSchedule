using Microsoft.EntityFrameworkCore;
using TeamSchedule.Data;
using TeamSchedule.Models;
using TeamSchedule.ViewModels;

namespace TeamSchedule.Services;

public class TeamService(
    ApplicationDbContext context,
    IAvailabilityService availabilityService,
    INotificationService notificationService) : ITeamService
{
    public static readonly TimeSpan ReminderInterval = TimeSpan.FromHours(24);

    public async Task<long> CreateTeamAsync(string userId, string teamName, string? description)
    {
        string inviteCode = await InviteCodeGenerator.GenerateUniqueAsync(context);

        var team = new Team
        {
            TeamName = teamName.Trim(),
            Description = description?.Trim(),
            OwnerUserId = userId,
            InviteCode = inviteCode,
            CreatedAt = DateTime.UtcNow
        };

        team.Members.Add(new TeamMember
        {
            UserId = userId,
            Role = TeamRole.Owner,
            JoinedAt = DateTime.UtcNow
        });

        // Team and owner membership are saved together in one transaction
        context.Teams.Add(team);
        await context.SaveChangesAsync();

        return team.TeamId;
    }

    public async Task<bool> JoinTeamByInviteCodeAsync(string userId, string inviteCode)
    {
        var cleanCode = inviteCode.Trim().ToUpper();
        var team = await context.Teams
            .FirstOrDefaultAsync(t => t.InviteCode == cleanCode);

        if (team == null) return false;

        var existingMember = await context.TeamMembers
            .FirstOrDefaultAsync(m => m.TeamId == team.TeamId && m.UserId == userId);

        if (existingMember == null)
        {
            context.TeamMembers.Add(new TeamMember
            {
                TeamId = team.TeamId,
                UserId = userId,
                Role = TeamRole.Member,
                JoinedAt = DateTime.UtcNow
            });
            await context.SaveChangesAsync();
        }

        return true;
    }

    public async Task<TeamListViewModel> GetUserTeamsAsync(string userId)
    {
        var memberShips = await context.TeamMembers
            .Include(m => m.Team)
            .ThenInclude(t => t!.Members)
            .Where(m => m.UserId == userId)
            .ToListAsync();

        var model = new TeamListViewModel();

        foreach (var membership in memberShips)
        {
            if (membership.Team == null) continue;

            model.MyTeams.Add(new TeamItemViewModel
            {
                TeamId = membership.Team.TeamId,
                TeamName = membership.Team.TeamName,
                Description = membership.Team.Description,
                InviteCode = membership.Team.InviteCode,
                MyRole = membership.Role,
                MemberCount = membership.Team.Members.Count,
                CreatedAt = membership.Team.CreatedAt
            });
        }

        return model;
    }

    public async Task<string> GetTeamNameForMemberAsync(long teamId, string userId)
    {
        var team = await context.Teams
            .AsNoTracking()
            .FirstOrDefaultAsync(t => t.TeamId == teamId)
            ?? throw new InvalidOperationException("找不到該團隊。");

        var isMember = await context.TeamMembers
            .AnyAsync(m => m.TeamId == teamId && m.UserId == userId);
        if (!isMember)
        {
            throw new UnauthorizedAccessException("您不是該團隊的成員。");
        }

        return team.TeamName;
    }

    public async Task<TeamDetailViewModel> GetTeamDetailAsync(long teamId, string userId, int? year, int? month)
    {
        var team = await context.Teams
            .Include(t => t.Members)
            .ThenInclude(m => m.User)
            .Include(t => t.Activities)
            .ThenInclude(a => a.CandidateDates)
            .FirstOrDefaultAsync(t => t.TeamId == teamId)
            ?? throw new InvalidOperationException("找不到該團隊。");

        var membership = team.Members.FirstOrDefault(m => m.UserId == userId);
        if (membership == null)
        {
            throw new UnauthorizedAccessException("您不是該團隊的成員。");
        }

        var (targetYear, targetMonth) = CalendarMonthResolver.Resolve(year, month, TaiwanTime.Today);

        var calendarModel = await availabilityService.GetTeamCalendarMonthAsync(teamId, targetYear, targetMonth, userId);

        var model = new TeamDetailViewModel
        {
            TeamId = team.TeamId,
            TeamName = team.TeamName,
            Description = team.Description,
            InviteCode = team.InviteCode,
            MyRole = membership.Role,
            Calendar = calendarModel,
            Members = team.Members.Select(m => new TeamMemberItemViewModel
            {
                UserId = m.UserId,
                DisplayName = m.User?.DisplayName ?? m.User?.UserName ?? "未知使用者",
                Email = m.User?.Email ?? "",
                Role = m.Role,
                JoinedAt = m.JoinedAt
            }).ToList()
        };

        foreach (var act in team.Activities.OrderByDescending(a => a.CreatedAt))
        {
            var item = new ActivitySummaryViewModel
            {
                ActivityId = act.ActivityId,
                Title = act.Title,
                Description = act.Description,
                Status = act.Status,
                FinalDate = act.FinalDate,
                FinalStartTime = act.FinalStartTime,
                FinalEndTime = act.FinalEndTime,
                CandidateDatesCount = act.CandidateDates.Count,
                CreatedAt = act.CreatedAt
            };

            if (act.Status == ActivityStatus.Open)
            {
                model.OngoingActivities.Add(item);
            }
            else if (act.Status == ActivityStatus.Confirmed)
            {
                model.ConfirmedActivities.Add(item);
            }
        }

        return model;
    }

    public async Task<long> CreateActivityAsync(string userId, long teamId, string title, string? description, List<ActivityCandidateDateInput> candidateDates)
    {
        var isMember = await context.TeamMembers
            .AnyAsync(m => m.TeamId == teamId && m.UserId == userId);
        if (!isMember) throw new UnauthorizedAccessException("權限不足");

        var distinctDates = NormalizeCandidates(candidateDates);
        if (distinctDates.Any(d => d.Date < TaiwanTime.Today))
        {
            throw new InvalidOperationException("候選日期不能是過去的日期，請重新選擇。");
        }

        var activity = new TeamActivity
        {
            TeamId = teamId,
            Title = title.Trim(),
            Description = description?.Trim(),
            Status = ActivityStatus.Open,
            CreatedBy = userId,
            CreatedAt = DateTime.UtcNow
        };

        foreach (var d in distinctDates)
        {
            activity.CandidateDates.Add(new ActivityCandidateDate
            {
                CandidateDate = d.Date,
                StartTime = d.StartTime,
                EndTime = d.EndTime
            });
        }

        // Activity and candidate dates are saved together in one transaction
        context.TeamActivities.Add(activity);
        await context.SaveChangesAsync();

        await context.Entry(activity).Reference(a => a.Team).LoadAsync();
        var members = await GetTeamMembersForNotificationAsync(teamId);
        var others = members.Where(m => m.Id != userId).ToList();
        if (others.Count > 0)
        {
            await notificationService.SendActivityCreatedAsync(activity, members.First(m => m.Id == userId).DisplayName, others);
        }
        return activity.ActivityId;
    }

    public async Task<EditActivityViewModel> GetActivityForEditAsync(string userId, long activityId)
    {
        var activity = await GetManagedActivityAsync(userId, activityId);
        return new EditActivityViewModel
        {
            ActivityId = activityId,
            Title = activity.Title,
            Description = activity.Description
        };
    }

    public async Task UpdateActivityAsync(string userId, long activityId, string title, string? description)
    {
        var activity = await GetManagedActivityAsync(userId, activityId);
        activity.Title = title.Trim();
        activity.Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        await context.SaveChangesAsync();
    }

    private async Task<TeamActivity> GetManagedActivityAsync(string userId, long activityId)
    {
        var activity = await context.TeamActivities.FirstOrDefaultAsync(a => a.ActivityId == activityId)
            ?? throw new InvalidOperationException("找不到該活動。");

        if (!await CanManageActivityAsync(activity, userId)) throw new UnauthorizedAccessException("您沒有權限編輯此活動。");
        if (activity.Status == ActivityStatus.Cancelled) throw new InvalidOperationException("此活動已取消，無法編輯。");

        return activity;
    }

    public async Task<EditCandidatesViewModel> GetCandidatesForEditAsync(string userId, long activityId)
    {
        var activity = await GetEditableActivityAsync(userId, activityId);
        var candidates = activity.CandidateDates
            .OrderBy(c => c.CandidateDate).ThenBy(c => c.StartTime)
            .Select(c => (
                Text: $"{c.CandidateDate:yyyy-MM-dd} {ScheduleTimeFormatter.FormatInput(c.StartTime, c.EndTime)}".TrimEnd(),
                Votes: c.Responses.Count))
            .ToList();

        return new EditCandidatesViewModel
        {
            ActivityId = activityId,
            Title = activity.Title,
            CandidateDatesInput = string.Join("\n", candidates.Select(c => c.Text)),
            VotedCandidates = candidates.Where(c => c.Votes > 0).ToList()
        };
    }

    public async Task<(int Added, int Removed)> UpdateCandidatesAsync(string userId, long activityId, List<ActivityCandidateDateInput> candidateDates)
    {
        var activity = await GetEditableActivityAsync(userId, activityId);
        var wanted = NormalizeCandidates(candidateDates);
        var existing = activity.CandidateDates.ToDictionary(c => new ActivityCandidateDateInput
        {
            Date = c.CandidateDate.Date,
            StartTime = c.StartTime,
            EndTime = c.EndTime
        });

        // 原本就有的日期即使已過去也可以保留，只限制新增的部分
        var added = wanted.Where(c => !existing.ContainsKey(c)).ToList();
        if (added.Any(c => c.Date < TaiwanTime.Today))
        {
            throw new InvalidOperationException("新增的候選日期不能是過去的日期，請重新選擇。");
        }

        // 修改時段等同移除舊時段再新增；舊時段的投票由資料庫連帶刪除
        var removed = existing.Where(e => !wanted.Contains(e.Key)).Select(e => e.Value).ToList();
        context.ActivityCandidateDates.RemoveRange(removed);
        context.ActivityCandidateDates.AddRange(added.Select(c => new ActivityCandidateDate
        {
            ActivityId = activityId,
            CandidateDate = c.Date,
            StartTime = c.StartTime,
            EndTime = c.EndTime
        }));

        await context.SaveChangesAsync();
        return (added.Count, removed.Count);
    }

    /// <summary>活動建立者、團隊擁有者與管理員可管理活動。</summary>
    private async Task<bool> CanManageActivityAsync(TeamActivity activity, string userId) =>
        activity.CreatedBy == userId ||
        await context.TeamMembers.AnyAsync(m =>
            m.TeamId == activity.TeamId &&
            m.UserId == userId &&
            (m.Role == TeamRole.Owner || m.Role == TeamRole.Admin));

    private async Task<TeamActivity> GetEditableActivityAsync(string userId, long activityId)
    {
        var activity = await context.TeamActivities
            .Include(a => a.Team)
            .Include(a => a.CandidateDates)
            .ThenInclude(c => c.Responses)
            .FirstOrDefaultAsync(a => a.ActivityId == activityId)
            ?? throw new InvalidOperationException("找不到該活動。");

        if (!await CanManageActivityAsync(activity, userId))
        {
            throw new UnauthorizedAccessException("您沒有權限編輯此活動。");
        }

        if (activity.Status != ActivityStatus.Open)
        {
            throw new InvalidOperationException("此活動已定案或取消，無法編輯投票時間。");
        }

        return activity;
    }

    /// <summary>檢查時間順序與數量，並移除重複的時段。</summary>
    private static List<ActivityCandidateDateInput> NormalizeCandidates(List<ActivityCandidateDateInput> candidateDates)
    {
        foreach (var c in candidateDates)
        {
            if (c.EndTime.HasValue && !c.StartTime.HasValue)
            {
                throw new InvalidOperationException($"{c.Date:yyyy-MM-dd} 的結束時間需搭配開始時間。");
            }
            if (c.StartTime.HasValue && c.EndTime == c.StartTime)
            {
                throw new InvalidOperationException($"{c.Date:yyyy-MM-dd} 的結束時間不能與開始時間相同。");
            }
            var slot = new TimeSlot(c.Date, c.StartTime, c.EndTime);
            if (slot.IsOvernight && slot.EndAt - slot.StartAt > TimeSpan.FromHours(TimeSlot.MaxOvernightHours))
            {
                throw new InvalidOperationException($"{c.Date:yyyy-MM-dd} 的結束時間早於開始時間，會視為隔日；跨午夜時段最長 {TimeSlot.MaxOvernightHours} 小時，請確認時間是否填反。");
            }
        }

        var distinctDates = candidateDates
            .Select(c => c with { Date = c.Date.Date })
            .Distinct()
            .OrderBy(d => d.Date)
            .ToList();

        if (distinctDates.Count == 0)
        {
            throw new InvalidOperationException("請至少提供一個候選日期。");
        }

        if (distinctDates.Select(d => d.Date).Distinct().Count() > 30)
        {
            throw new InvalidOperationException("候選日期最多 30 個，請精簡選擇。");
        }

        return distinctDates;
    }

    public async Task<ActivityDetailViewModel> GetActivityDetailAsync(long activityId, string userId)
    {
        var activity = await context.TeamActivities
            .Include(a => a.Team)
            .ThenInclude(t => t!.Members)
            .ThenInclude(m => m.User)
            .Include(a => a.CandidateDates)
            .ThenInclude(c => c.Responses)
            .FirstOrDefaultAsync(a => a.ActivityId == activityId)
            ?? throw new InvalidOperationException("找不到該活動。");

        var isMember = activity.Team?.Members.Any(m => m.UserId == userId) ?? false;
        if (!isMember) throw new UnauthorizedAccessException("您不是該團隊成員。");

        var model = new ActivityDetailViewModel
        {
            ActivityId = activity.ActivityId,
            TeamId = activity.TeamId,
            TeamName = activity.Team?.TeamName ?? "",
            Title = activity.Title,
            Description = activity.Description,
            Status = activity.Status,
            FinalDate = activity.FinalDate,
            FinalStartTime = activity.FinalStartTime,
            FinalEndTime = activity.FinalEndTime,
            CanManage = await CanManageActivityAsync(activity, userId)
        };

        if (model.CanManage && activity.Status == ActivityStatus.Open && notificationService.IsEmailConfigured)
        {
            model.PendingVoters = GetPendingVoters(activity, userId).Select(m => m.User!.DisplayName).ToList();
            var nextReminder = activity.LastRemindedAt + ReminderInterval;
            model.NextReminderAt = nextReminder > DateTime.UtcNow ? nextReminder : null;
        }

        foreach (var cand in activity.CandidateDates.OrderBy(c => c.CandidateDate).ThenBy(c => c.StartTime))
        {
            var myResp = cand.Responses.FirstOrDefault(r => r.UserId == userId)?.ResponseStatus;

            model.CandidateDates.Add(new CandidateDateItemViewModel
            {
                CandidateDateId = cand.CandidateDateId,
                CandidateDate = cand.CandidateDate,
                StartTime = cand.StartTime,
                EndTime = cand.EndTime,
                JoinCount = cand.Responses.Count(r => r.ResponseStatus == ActivityResponseStatus.Join),
                DeclineCount = cand.Responses.Count(r => r.ResponseStatus == ActivityResponseStatus.Decline),
                MaybeCount = cand.Responses.Count(r => r.ResponseStatus == ActivityResponseStatus.Maybe),
                MyResponse = myResp
            });
        }

        if (activity.Status == ActivityStatus.Open)
        {
            await FillPersonalScheduleAsync(userId, model.CandidateDates);
        }

        var allMembers = activity.Team?.Members ?? new List<TeamMember>();
        foreach (var mem in allMembers)
        {
            var memResp = new ActivityMemberResponseViewModel
            {
                UserId = mem.UserId,
                DisplayName = mem.User?.DisplayName ?? mem.User?.UserName ?? "成員"
            };

            foreach (var cand in activity.CandidateDates)
            {
                var r = cand.Responses.FirstOrDefault(x => x.UserId == mem.UserId);
                if (r != null)
                {
                    memResp.Responses[cand.CandidateDateId] = r.ResponseStatus;
                }
            }

            model.MemberResponses.Add(memResp);
        }

        return model;
    }

    private async Task FillPersonalScheduleAsync(string userId, List<CandidateDateItemViewModel> candidates)
    {
        // 跨午夜的候選時段也要比對隔天的活動
        var dates = candidates.SelectMany(c => new[] { c.CandidateDate, c.CandidateDate.AddDays(1) }).ToList();
        var days = await availabilityService.GetDaysAsync(userId, dates);

        foreach (var candidate in candidates)
        {
            var day = days[candidate.CandidateDate.Date];
            var nextDay = days[candidate.CandidateDate.Date.AddDays(1)];
            candidate.MyActivities = day.Activities
                .Union(nextDay.Activities.Where(a => a.Overlaps(candidate.Slot)))
                .ToList();
            if (candidate.MyResponse != null) continue;

            var status = candidate.MyActivities.Any(a => a.Overlaps(candidate.Slot)) ? AvailabilityStatus.Busy : day.BaseStatus;
            candidate.SuggestedResponse = status switch
            {
                AvailabilityStatus.Available => ActivityResponseStatus.Join,
                AvailabilityStatus.Busy => ActivityResponseStatus.Decline,
                AvailabilityStatus.Maybe => ActivityResponseStatus.Maybe,
                _ => null
            };
        }
    }

    public async Task RespondActivityAsync(
    string userId,
    long activityId,
    long candidateDateId,
    ActivityResponseStatus responseStatus)
    {
        // 1. 驗證回覆狀態是否為合法列舉值
        if (!Enum.IsDefined(typeof(ActivityResponseStatus), responseStatus))
        {
            throw new InvalidOperationException("無效的活動回覆狀態。");
        }

        await EnsureCanRespondAsync(userId, activityId);

        // 2. 確認候選日期確實屬於這個活動
        var candidateExists = await context.ActivityCandidateDates
            .AnyAsync(c =>
                c.ActivityId == activityId &&
                c.CandidateDateId == candidateDateId);

        if (!candidateExists)
        {
            throw new InvalidOperationException("候選日期與活動不一致。");
        }

        // 3. 新增或更新使用者回覆
        var existing = await context.ActivityResponses
            .FirstOrDefaultAsync(r =>
                r.ActivityId == activityId &&
                r.CandidateDateId == candidateDateId &&
                r.UserId == userId);

        if (existing == null)
        {
            context.ActivityResponses.Add(new ActivityResponse
            {
                ActivityId = activityId,
                CandidateDateId = candidateDateId,
                UserId = userId,
                ResponseStatus = responseStatus,
                UpdatedAt = DateTime.UtcNow
            });
        }
        else
        {
            existing.ResponseStatus = responseStatus;
            existing.UpdatedAt = DateTime.UtcNow;
        }

        await context.SaveChangesAsync();
    }

    public async Task<int> RespondUnansweredAsync(string userId, long activityId, IReadOnlyDictionary<long, ActivityResponseStatus> responses)
    {
        if (responses.Count == 0 || responses.Values.Any(r => !Enum.IsDefined(r)))
        {
            throw new InvalidOperationException("投票資料不完整或格式不正確。");
        }

        await EnsureCanRespondAsync(userId, activityId);

        var candidateIds = await context.ActivityCandidateDates
            .Where(c => c.ActivityId == activityId)
            .Select(c => c.CandidateDateId)
            .ToListAsync();
        if (responses.Keys.Except(candidateIds).Any())
        {
            throw new InvalidOperationException("候選日期與活動不一致。");
        }

        var answeredIds = await context.ActivityResponses
            .Where(r => r.ActivityId == activityId && r.UserId == userId)
            .Select(r => r.CandidateDateId)
            .ToListAsync();

        var newResponses = responses
            .Where(r => !answeredIds.Contains(r.Key))
            .Select(r => new ActivityResponse
            {
                ActivityId = activityId,
                CandidateDateId = r.Key,
                UserId = userId,
                ResponseStatus = r.Value,
                UpdatedAt = DateTime.UtcNow
            })
            .ToList();

        context.ActivityResponses.AddRange(newResponses);
        await context.SaveChangesAsync();
        return newResponses.Count;
    }

    private async Task EnsureCanRespondAsync(string userId, long activityId)
    {
        // 確認活動存在
        var activity = await context.TeamActivities
            .AsNoTracking()
            .FirstOrDefaultAsync(a => a.ActivityId == activityId)
            ?? throw new InvalidOperationException("找不到指定的活動。");

        // 確認使用者是活動所屬團隊的成員
        var isMember = await context.TeamMembers
            .AnyAsync(m =>
                m.TeamId == activity.TeamId &&
                m.UserId == userId);

        if (!isMember)
        {
            throw new UnauthorizedAccessException("您不是該活動所屬團隊的成員。");
        }

        // 只有尚在調查中的活動可以投票
        if (activity.Status != ActivityStatus.Open)
        {
            throw new InvalidOperationException("此活動已定案或取消，無法再進行回覆。");
        }
    }

    /// <summary>還有未過期的候選時段沒有回覆的成員；不含操作者本人。</summary>
    private static List<TeamMember> GetPendingVoters(TeamActivity activity, string userId)
    {
        var upcoming = activity.CandidateDates.Where(c => c.CandidateDate.Date >= TaiwanTime.Today).ToList();
        return activity.Team!.Members
            .Where(m => m.UserId != userId && upcoming.Any(c => c.Responses.All(r => r.UserId != m.UserId)))
            .ToList();
    }

    public async Task<int> RemindVotersAsync(string userId, long activityId)
    {
        var activity = await context.TeamActivities
            .AsNoTracking()
            .Include(a => a.Team)
            .ThenInclude(t => t!.Members)
            .ThenInclude(m => m.User)
            .Include(a => a.CandidateDates)
            .ThenInclude(c => c.Responses)
            .AsSplitQuery()
            .FirstOrDefaultAsync(a => a.ActivityId == activityId)
            ?? throw new InvalidOperationException("找不到該活動。");

        if (!await CanManageActivityAsync(activity, userId)) throw new UnauthorizedAccessException("您沒有權限提醒此活動的成員。");
        if (activity.Status != ActivityStatus.Open) throw new InvalidOperationException("此活動已定案或取消，不需要再提醒投票。");
        if (!notificationService.IsEmailConfigured) throw new InvalidOperationException("網站目前無法寄送 Email，沒有寄出提醒。");

        var recipients = GetPendingVoters(activity, userId).Select(m => m.User!).ToList();
        if (recipients.Count == 0) throw new InvalidOperationException("其他成員都已完成投票，不需要提醒。");

        // 先以單一更新占用這次提醒，避免兩位管理者同時按下而重複寄信
        var now = DateTime.UtcNow;
        var earliest = now - ReminderInterval;
        var claimed = await context.TeamActivities
            .Where(a => a.ActivityId == activityId && (a.LastRemindedAt == null || a.LastRemindedAt <= earliest))
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.LastRemindedAt, now));
        if (claimed == 0) throw new InvalidOperationException($"每個活動 {ReminderInterval.TotalHours} 小時內只能提醒一次，請稍後再試。");

        if (!await notificationService.SendVoteReminderAsync(activity, recipients))
        {
            await context.TeamActivities
                .Where(a => a.ActivityId == activityId)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.LastRemindedAt, activity.LastRemindedAt));
            throw new InvalidOperationException("提醒信寄送失敗，請稍後再試。");
        }

        return recipients.Count;
    }

    public async Task ConfirmActivityAsync(string userId, long activityId, long candidateDateId)
    {
        var activity = await context.TeamActivities
            .Include(a => a.Team)
            .FirstOrDefaultAsync(a => a.ActivityId == activityId)
            ?? throw new InvalidOperationException("找不到該活動。");

        if (!await CanManageActivityAsync(activity, userId)) throw new UnauthorizedAccessException("您沒有權限確認此活動。");

        if (activity.Status == ActivityStatus.Cancelled)
        {
            throw new InvalidOperationException("此活動已取消，無法再進行定案。");
        }

        var candidate = await context.ActivityCandidateDates
            .FirstOrDefaultAsync(c => c.ActivityId == activityId && c.CandidateDateId == candidateDateId)
            ?? throw new InvalidOperationException("無效的候選日期。");

        activity.FinalDate = candidate.CandidateDate;
        activity.FinalStartTime = candidate.StartTime;
        activity.FinalEndTime = candidate.EndTime;
        activity.Status = ActivityStatus.Confirmed;
        activity.ConfirmedAt = DateTime.UtcNow;

        // Query all members who selected Join for this date
        var joinedUserIds = await context.ActivityResponses
            .Where(r => r.ActivityId == activityId && r.CandidateDateId == candidateDateId && r.ResponseStatus == ActivityResponseStatus.Join)
            .Select(r => r.UserId)
            .ToListAsync();

        // Add new distinct participants
        var distinctJoinedUserIds = joinedUserIds.Distinct().ToList();
        foreach (var jUserId in distinctJoinedUserIds)
        {
            context.ActivityParticipants.Add(new ActivityParticipant
            {
                ActivityId = activityId,
                UserId = jUserId,
                ParticipationStatus = ParticipationStatus.Joined,
                JoinedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            });
        }

        await context.ExecuteInTransactionAsync(async () =>
        {
            // Clear existing participants first to avoid EF Core INSERT-before-DELETE unique index violation
            await context.ActivityParticipants.Where(p => p.ActivityId == activityId).ExecuteDeleteAsync();

            // 交易提交前不可視為已儲存，否則斷線重做時會漏掉這些變更
            await context.SaveChangesAsync(acceptAllChangesOnSuccess: false);
        });
        context.ChangeTracker.AcceptAllChanges();

        var recipients = await GetTeamMembersForNotificationAsync(activity.TeamId);
        await notificationService.SendActivityConfirmedAsync(activity, recipients);
    }

    public async Task CancelActivityAsync(string userId, long activityId)
    {
        var activity = await context.TeamActivities
            .Include(a => a.Team)
            .FirstOrDefaultAsync(a => a.ActivityId == activityId)
            ?? throw new InvalidOperationException("找不到該活動。");

        if (!await CanManageActivityAsync(activity, userId)) throw new UnauthorizedAccessException("您沒有權限取消此活動。");

        activity.Status = ActivityStatus.Cancelled;
        await context.SaveChangesAsync();

        var recipients = await GetTeamMembersForNotificationAsync(activity.TeamId);
        await notificationService.SendActivityCancelledAsync(activity, recipients);
    }

    public async Task<TeamActivity> GetActivityForExportAsync(long activityId, string userId)
    {
        var activity = await context.TeamActivities
            .Include(a => a.Team)
            .ThenInclude(t => t!.Members)
            .FirstOrDefaultAsync(a => a.ActivityId == activityId)
            ?? throw new InvalidOperationException("找不到該活動。");

        var isMember = activity.Team?.Members.Any(m => m.UserId == userId) ?? false;
        if (!isMember) throw new UnauthorizedAccessException("您不是該團隊成員。");

        if (activity.Status != ActivityStatus.Confirmed || !activity.FinalDate.HasValue)
        {
            throw new InvalidOperationException("此活動尚未定案，無法匯出行事曆。");
        }

        return activity;
    }

    private async Task<IReadOnlyList<ApplicationUser>> GetTeamMembersForNotificationAsync(long teamId)
    {
        return await context.TeamMembers
            .Where(m => m.TeamId == teamId)
            .Select(m => m.User!)
            .ToListAsync();
    }
}
