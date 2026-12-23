using System.Diagnostics;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TeamSchedule.Data;
using TeamSchedule.Models;
using TeamSchedule.Services;
using TeamSchedule.ViewModels;

namespace TeamSchedule.Controllers;

public class HomeController : Controller
{
    private readonly ApplicationDbContext _context;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly IAvailabilityService _availabilityService;

    public HomeController(
        ApplicationDbContext context,
        UserManager<ApplicationUser> userManager,
        IAvailabilityService availabilityService)
    {
        _context = context;
        _userManager = userManager;
        _availabilityService = availabilityService;
    }

    public async Task<IActionResult> Index()
    {
        var model = new HomeDashboardViewModel
        {
            IsAuthenticated = User.Identity?.IsAuthenticated ?? false
        };

        if (model.IsAuthenticated)
        {
            var user = await _userManager.GetUserAsync(User);
            if (user != null)
            {
                model.UserName = user.DisplayName ?? user.UserName;

                // 1. 查詢使用者加入的團隊
                var joinedTeamIds = await _context.TeamMembers
                    .Where(m => m.UserId == user.Id)
                    .Select(m => m.TeamId)
                    .ToListAsync();

                model.MyTeamsCount = joinedTeamIds.Count;

                // 2. 查詢加入團隊中的進行中與已確定活動數量
                var teamActivities = await _context.TeamActivities
                    .Include(a => a.Team)
                    .Include(a => a.CandidateDates)
                    .Where(a => joinedTeamIds.Contains(a.TeamId))
                    .OrderByDescending(a => a.CreatedAt)
                    .ToListAsync();

                model.OpenActivitiesCount = teamActivities.Count(a => a.Status == ActivityStatus.Open);
                model.ConfirmedActivitiesCount = teamActivities.Count(a => a.Status == ActivityStatus.Confirmed);

                // 3. 查詢真實近期活動動態 (前 5 筆)
                var candidateIds = teamActivities.SelectMany(a => a.CandidateDates).Select(c => c.CandidateDateId).ToList();
                var userResponses = await _context.ActivityResponses
                    .Where(r => r.UserId == user.Id && candidateIds.Contains(r.CandidateDateId))
                    .ToListAsync();

                foreach (var act in teamActivities.Take(5))
                {
                    ActivityResponseStatus? myRespStatus = null;
                    var actCandIds = act.CandidateDates.Select(c => c.CandidateDateId).ToList();
                    var myResp = userResponses.FirstOrDefault(r => actCandIds.Contains(r.CandidateDateId));
                    if (myResp != null)
                    {
                        myRespStatus = myResp.ResponseStatus;
                    }

                    model.RecentActivities.Add(new HomeActivityItemViewModel
                    {
                        ActivityId = act.ActivityId,
                        TeamId = act.TeamId,
                        ActivityTitle = act.Title,
                        TeamName = act.Team?.TeamName ?? "團隊",
                        DisplayDate = act.Status == ActivityStatus.Confirmed ? act.FinalDate : act.CandidateDates.FirstOrDefault()?.CandidateDate,
                        Status = act.Status,
                        CandidateCount = act.CandidateDates.Count,
                        MyResponseStatus = myRespStatus,
                        StatusText = act.Status == ActivityStatus.Confirmed ? "已確認" : (myRespStatus.HasValue ? "已回覆" : "等待回覆")
                    });
                }

                // 4. 抓取真實第一個團隊的 4 色填充月曆預覽 (如有團隊與活動)
                if (joinedTeamIds.Any())
                {
                    var featuredTeamId = joinedTeamIds.First();
                    var featuredTeam = await _context.Teams.FirstOrDefaultAsync(t => t.TeamId == featuredTeamId);
                    var featuredAct = teamActivities.FirstOrDefault(a => a.TeamId == featuredTeamId);

                    if (featuredTeam != null)
                    {
                        model.FeaturedTeamName = featuredTeam.TeamName;
                        model.FeaturedActivityTitle = featuredAct?.Title ?? "團隊活動排程";

                        var monthCalendar = await _availabilityService.GetTeamCalendarMonthAsync(featuredTeamId, DateTime.Today.Year, DateTime.Today.Month, user.Id);
                        var upcomingDays = monthCalendar.Days.Where(d => d.Date >= DateTime.Today).Take(4).ToList();

                        if (upcomingDays.Any())
                        {
                            var maxAvailable = upcomingDays.Max(d => d.AvailableCount);

                            foreach (var d in upcomingDays)
                            {
                                model.PreviewCandidateDates.Add(new HomeCandidatePreviewItem
                                {
                                    Date = d.Date,
                                    AvailableCount = d.AvailableCount,
                                    TotalMembersCount = d.TotalMemberCount,
                                    AvailablePercent = d.AvailablePercent,
                                    BusyPercent = d.BusyPercent,
                                    MaybePercent = d.MaybePercent,
                                    UnsetPercent = d.UnsetPercent,
                                    IsRecommended = d.AvailableCount > 0 && d.AvailableCount == maxAvailable
                                });
                            }
                        }
                    }
                }
            }
        }

        return View(model);
    }

    public IActionResult Privacy()
    {
        return View();
    }

    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error()
    {
        ViewData["SkipUserLookup"] = true;
        return View(new ErrorViewModel
        {
            Title = "網站發生錯誤",
            Message = "剛才的操作沒有完成，請稍後再試。如果持續發生，請將下方的錯誤代碼提供給網站管理員。",
            RequestId = Activity.Current?.Id ?? HttpContext.TraceIdentifier
        });
    }

    /// <summary>沒有內容的 4xx、5xx 回應會重新執行到這裡；直接開啟時視為找不到頁面。</summary>
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult HttpStatus(int id)
    {
        var code = HttpContext.Features.Get<IStatusCodeReExecuteFeature>() == null ? StatusCodes.Status404NotFound : id;
        Response.StatusCode = code;
        return View("Error", code switch
        {
            StatusCodes.Status404NotFound => new ErrorViewModel
            {
                Icon = "bi-search",
                Title = "找不到這個頁面",
                Message = "網址可能有誤，或內容已經被刪除。"
            },
            StatusCodes.Status400BadRequest => new ErrorViewModel
            {
                Title = "無法處理這個操作",
                Message = "頁面可能已經過期，請回到上一頁重新整理後再試一次。"
            },
            _ => new ErrorViewModel { Title = "無法完成這個操作", Message = $"請稍後再試一次（狀態碼 {code}）。" }
        });
    }
}
