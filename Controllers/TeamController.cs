using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using TeamSchedule.Models;
using TeamSchedule.Services;
using TeamSchedule.ViewModels;

namespace TeamSchedule.Controllers;

[Authorize]
public class TeamController(
    ITeamService teamService,
    ITeamSettingsService teamSettingsService,
    UserManager<ApplicationUser> userManager) : Controller
{
    public const string JoinRateLimitPolicy = "join-team";

    public async Task<IActionResult> Index()
    {
        var userId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId)) return Challenge();

        var model = await teamService.GetUserTeamsAsync(userId);
        return View(model);
    }

    public IActionResult Create()
    {
        return View(new CreateTeamViewModel());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(CreateTeamViewModel model)
    {
        if (!ModelState.IsValid) return View(model);

        var userId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId)) return Challenge();

        var teamId = await teamService.CreateTeamAsync(userId, model.TeamName, model.Description);
        TempData["SuccessMessage"] = "成功建立團隊！";

        return RedirectToAction(nameof(Detail), new { id = teamId });
    }

    public IActionResult Join()
    {
        return View(new JoinTeamViewModel());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [EnableRateLimiting(JoinRateLimitPolicy)]
    public async Task<IActionResult> Join(JoinTeamViewModel model)
    {
        if (!ModelState.IsValid) return View(model);

        var userId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId)) return Challenge();

        var success = await teamService.JoinTeamByInviteCodeAsync(userId, model.InviteCode);
        if (!success)
        {
            ModelState.AddModelError(nameof(model.InviteCode), "無效的團隊邀請碼，請再次確認。");
            return View(model);
        }

        TempData["SuccessMessage"] = "已成功加入團隊！";
        return RedirectToAction(nameof(Index));
    }

    public async Task<IActionResult> Detail(long id, int? year, int? month)
    {
        var userId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId)) return Challenge();

        try
        {
            var model = await teamService.GetTeamDetailAsync(id, userId, year, month);
            return View(model);
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (InvalidOperationException)
        {
            return NotFound();
        }
    }

    public async Task<IActionResult> Settings(long id)
    {
        var userId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId)) return Challenge();

        try
        {
            return View(await teamSettingsService.GetSettingsAsync(userId, id));
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Settings(long id, [Bind(Prefix = "Input")] CreateTeamViewModel input)
    {
        if (ModelState.IsValid)
        {
            return await ChangeSettingsAsync(id,
                userId => teamSettingsService.UpdateTeamAsync(userId, id, input.TeamName, input.Description),
                "已更新團隊資料。");
        }

        var userId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId)) return Challenge();

        try
        {
            var model = await teamSettingsService.GetSettingsAsync(userId, id);
            model.Input = input;
            return View(model);
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> ResetInviteCode(long id) =>
        ChangeSettingsAsync(id, userId => teamSettingsService.ResetInviteCodeAsync(userId, id), "已重設邀請碼。");

    [HttpPost]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> RemoveMember(long id, string? memberId) =>
        ChangeSettingsAsync(id, userId => teamSettingsService.RemoveMemberAsync(userId, id, memberId ?? ""), "已移除成員。");

    [HttpPost]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> SetAdmin(long id, string? memberId, bool isAdmin) =>
        ChangeSettingsAsync(id, userId => teamSettingsService.SetAdminAsync(userId, id, memberId ?? "", isAdmin),
            isAdmin ? "已設為管理員。" : "已取消管理員。");

    [HttpPost]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> TransferTeam(long id, string? newOwnerId) =>
        ChangeSettingsAsync(id, userId => teamSettingsService.TransferTeamAsync(userId, id, newOwnerId ?? ""), "已轉移團隊擁有權。");

    [HttpPost]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> LeaveTeam(long id) =>
        ChangeSettingsAsync(id, userId => teamSettingsService.LeaveTeamAsync(userId, id), "已離開團隊。", nameof(Index));

    [HttpPost]
    [ValidateAntiForgeryToken]
    public Task<IActionResult> DeleteTeam(long id) =>
        ChangeSettingsAsync(id, userId => teamSettingsService.DeleteTeamAsync(userId, id), "已刪除團隊。", nameof(Index));

    private async Task<IActionResult> ChangeSettingsAsync(
        long teamId, Func<string, Task> action, string successMessage, string successAction = nameof(Settings))
    {
        var userId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId)) return Challenge();

        try
        {
            await action(userId);
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (InvalidOperationException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
            return RedirectToAction(nameof(Settings), new { id = teamId });
        }

        TempData["SuccessMessage"] = successMessage;
        return RedirectToAction(successAction, successAction == nameof(Settings) ? new { id = teamId } : null);
    }

    public async Task<IActionResult> CreateActivity(long teamId)
    {
        var userId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId)) return Challenge();

        try
        {
            var teamName = await teamService.GetTeamNameForMemberAsync(teamId, userId);
            var model = new CreateActivityViewModel
            {
                TeamId = teamId,
                TeamName = teamName
            };

            return View(model);
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (InvalidOperationException)
        {
            return NotFound();
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateActivity(CreateActivityViewModel model)
    {
        var userId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId)) return Challenge();

        if (string.IsNullOrWhiteSpace(model.CandidateDatesInput))
        {
            ModelState.AddModelError(nameof(model.CandidateDatesInput), "請至少輸入一個候選日期。");
        }

        if (!ModelState.IsValid) return View(model);

        var candidates = ParseCandidates(model.CandidateDatesInput, nameof(model.CandidateDatesInput));
        if (candidates == null) return View(model);

        try
        {
            var activityId = await teamService.CreateActivityAsync(userId, model.TeamId, model.Title, model.Description, candidates);
            TempData["SuccessMessage"] = "已成功建立團隊活動！";

            return RedirectToAction(nameof(ActivityDetail), new { id = activityId });
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (InvalidOperationException ex)
        {
            ModelState.AddModelError(nameof(model.CandidateDatesInput), ex.Message);
            return View(model);
        }
    }

    public async Task<IActionResult> EditActivity(long id)
    {
        var userId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId)) return Challenge();

        try
        {
            return View(await teamService.GetActivityForEditAsync(userId, id));
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (InvalidOperationException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
            return RedirectToAction(nameof(ActivityDetail), new { id });
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> EditActivity(long id, EditActivityViewModel model)
    {
        var userId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId)) return Challenge();

        try
        {
            if (!ModelState.IsValid)
            {
                // 重新顯示頁面前先確認權限與活動狀態
                await teamService.GetActivityForEditAsync(userId, id);
                model.ActivityId = id;
                return View(model);
            }

            await teamService.UpdateActivityAsync(userId, id, model.Title, model.Description);
            TempData["SuccessMessage"] = "已更新活動名稱與說明。";
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (InvalidOperationException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }

        return RedirectToAction(nameof(ActivityDetail), new { id });
    }

    public async Task<IActionResult> EditCandidates(long id)
    {
        var userId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId)) return Challenge();

        try
        {
            return View(await teamService.GetCandidatesForEditAsync(userId, id));
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (InvalidOperationException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
            return RedirectToAction(nameof(ActivityDetail), new { id });
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> EditCandidates(long id, string? candidateDatesInput)
    {
        var userId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId)) return Challenge();

        const string fieldName = nameof(EditCandidatesViewModel.CandidateDatesInput);
        try
        {
            // 先確認權限與活動狀態，輸入有誤時也需要這份資料重新顯示頁面
            var model = await teamService.GetCandidatesForEditAsync(userId, id);
            model.CandidateDatesInput = candidateDatesInput ?? "";

            var candidates = ParseCandidates(model.CandidateDatesInput, fieldName);
            if (candidates == null) return View(model);

            try
            {
                var (added, removed) = await teamService.UpdateCandidatesAsync(userId, id, candidates);
                TempData["SuccessMessage"] = added + removed == 0
                    ? "投票時間沒有變動。"
                    : $"已更新投票時間：新增 {added} 個、移除 {removed} 個時段。";
            }
            catch (InvalidOperationException ex)
            {
                ModelState.AddModelError(fieldName, ex.Message);
                return View(model);
            }
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (InvalidOperationException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }

        return RedirectToAction(nameof(ActivityDetail), new { id });
    }

    /// <summary>解析候選日期清單；格式有誤時加入 ModelState 錯誤並回傳 null。日期範圍與時間順序由服務檢查。</summary>
    private List<ActivityCandidateDateInput>? ParseCandidates(string input, string fieldName)
    {
        var candidates = new List<ActivityCandidateDateInput>();
        foreach (var part in input.Split([',', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var candidate = ParseCandidateInput(part);
            if (candidate == null)
            {
                ModelState.AddModelError(fieldName, $"無法解析「{part}」，請使用 YYYY-MM-DD 或 YYYY-MM-DD HH:mm~HH:mm 格式。");
                return null;
            }

            candidates.Add(candidate);
        }

        return candidates;
    }

    internal static ActivityCandidateDateInput? ParseCandidateInput(string input)
    {
        var segments = input.Split(new[] { '~', '～' }, StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length is not (1 or 2)) return null;

        var startText = segments[0].Trim();
        if (!DateTime.TryParse(startText, out var start)) return null;

        // 明確輸入 00:00 代表午夜開始，未輸入時間才視為整天
        bool hasStartTime = start.TimeOfDay != TimeSpan.Zero || startText.Contains(':');

        TimeSpan? endTime = null;
        if (segments.Length == 2)
        {
            // 「17」會被解析為 17 天，需排除超出單日範圍的值
            if (!TimeSpan.TryParse(segments[1].Trim(), out var parsedEnd) ||
                parsedEnd < TimeSpan.Zero || parsedEnd >= TimeSpan.FromDays(1))
            {
                return null;
            }
            endTime = parsedEnd;
        }

        return new ActivityCandidateDateInput
        {
            Date = start.Date,
            StartTime = hasStartTime ? start.TimeOfDay : null,
            EndTime = endTime
        };
    }

    public async Task<IActionResult> ActivityDetail(long id)
    {
        var userId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId)) return Challenge();

        try
        {
            var model = await teamService.GetActivityDetailAsync(id, userId);
            return View(model);
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (InvalidOperationException)
        {
            return NotFound();
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RespondActivity(
    [FromBody] RespondActivityRequestModel? request)
    {
        var userId = userManager.GetUserId(User);

        if (string.IsNullOrEmpty(userId))
        {
            return Unauthorized(new
            {
                success = false,
                message = "登入狀態已失效，請重新登入。"
            });
        }

        if (request == null ||
            request.ActivityId <= 0 ||
            request.CandidateDateId <= 0)
        {
            return BadRequest(new
            {
                success = false,
                message = "活動投票資料不完整。"
            });
        }

        try
        {
            await teamService.RespondActivityAsync(
                userId,
                request.ActivityId,
                request.CandidateDateId,
                request.ResponseStatus);

            return Json(new
            {
                success = true
            });
        }
        catch (UnauthorizedAccessException ex)
        {
            return StatusCode(
                StatusCodes.Status403Forbidden,
                new
                {
                    success = false,
                    message = ex.Message
                });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new
            {
                success = false,
                message = ex.Message
            });
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RespondSuggested(
        long activityId, [Bind(Prefix = "votes")] Dictionary<long, ActivityResponseStatus>? votes)
    {
        var userId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId)) return Challenge();

        try
        {
            // 格式錯誤時不採用部分資料，交由服務統一回報
            var responses = ModelState.IsValid && votes != null ? votes : [];
            var count = await teamService.RespondUnansweredAsync(userId, activityId, responses);
            TempData["SuccessMessage"] = $"已送出 {count} 個日期的投票，仍可個別修改。";
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (InvalidOperationException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }

        return RedirectToAction(nameof(ActivityDetail), new { id = activityId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RemindVoters(long activityId)
    {
        var userId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId)) return Challenge();

        try
        {
            var count = await teamService.RemindVotersAsync(userId, activityId);
            TempData["SuccessMessage"] = $"已寄信提醒 {count} 位成員投票。";
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (InvalidOperationException ex)
        {
            TempData["ErrorMessage"] = ex.Message;
        }

        return RedirectToAction(nameof(ActivityDetail), new { id = activityId });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ConfirmActivity(long activityId, long candidateDateId)
    {
        var userId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId)) return Challenge();

        try
        {
            await teamService.ConfirmActivityAsync(userId, activityId, candidateDateId);
            TempData["SuccessMessage"] = "已成功確認活動最終日期！參加成員的該日期已被自動記錄為忙碌。";

            return RedirectToAction(nameof(ActivityDetail), new { id = activityId });
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (InvalidOperationException)
        {
            return NotFound();
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CancelActivity(long activityId)
    {
        var userId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId)) return Challenge();

        try
        {
            await teamService.CancelActivityAsync(userId, activityId);
            TempData["SuccessMessage"] = "已取消該活動，自動解除對成員該日期的占用！";

            return RedirectToAction(nameof(ActivityDetail), new { id = activityId });
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (InvalidOperationException)
        {
            return NotFound();
        }
    }

    public async Task<IActionResult> ExportIcs(long activityId)
    {
        var userId = userManager.GetUserId(User);
        if (string.IsNullOrEmpty(userId)) return Challenge();

        try
        {
            var activity = await teamService.GetActivityForExportAsync(activityId, userId);
            var teamName = activity.Team?.TeamName ?? "";

            var builder = new StringBuilder();
            builder.AppendLine("BEGIN:VCALENDAR");
            builder.AppendLine("VERSION:2.0");
            builder.AppendLine("PRODID:-//TeamSchedule//TeamSchedule//ZH-TW");
            builder.AppendLine("CALSCALE:GREGORIAN");
            builder.AppendLine("METHOD:PUBLISH");
            builder.AppendLine("BEGIN:VEVENT");
            builder.AppendLine($"UID:{activity.ActivityId}@teamschedule.local");
            builder.AppendLine($"DTSTAMP:{DateTime.UtcNow:yyyyMMddTHHmmssZ}");
            var finalDate = activity.FinalDate!.Value.Date;
            if (activity.FinalStartTime.HasValue)
            {
                var slot = new TimeSlot(finalDate, activity.FinalStartTime, activity.FinalEndTime);
                builder.AppendLine($"DTSTART:{slot.StartAt:yyyyMMddTHHmmss}");
                builder.AppendLine($"DTEND:{slot.EndAt:yyyyMMddTHHmmss}");
            }
            else
            {
                builder.AppendLine($"DTSTART;VALUE=DATE:{finalDate:yyyyMMdd}");
                builder.AppendLine($"DTEND;VALUE=DATE:{finalDate.AddDays(1):yyyyMMdd}");
            }
            builder.AppendLine($"SUMMARY:{EscapeIcsText(activity.Title)}");
            var description = string.IsNullOrWhiteSpace(activity.Description)
                ? $"團隊：{teamName}"
                : $"{activity.Description}\n團隊：{teamName}";
            builder.AppendLine($"DESCRIPTION:{EscapeIcsText(description)}");
            builder.AppendLine("END:VEVENT");
            builder.AppendLine("END:VCALENDAR");

            var fileName = $"{SanitizeFileName(activity.Title)}.ics";
            return File(Encoding.UTF8.GetBytes(builder.ToString()), "text/calendar", fileName);
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (InvalidOperationException)
        {
            return NotFound();
        }
    }

    private static string EscapeIcsText(string text)
    {
        return text
            .Replace("\\", "\\\\")
            .Replace(";", "\\;")
            .Replace(",", "\\,")
            .Replace("\r\n", "\\n")
            .Replace("\n", "\\n");
    }

    private static string SanitizeFileName(string name)
    {
        var invalidChars = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalidChars.Contains(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrEmpty(cleaned) ? "活動" : cleaned;
    }
}
