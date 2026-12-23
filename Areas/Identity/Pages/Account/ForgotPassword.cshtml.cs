using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TeamSchedule.Models;
using TeamSchedule.Services;

namespace TeamSchedule.Areas.Identity.Pages.Account;

public class ForgotPasswordModel(
    UserManager<ApplicationUser> userManager,
    INotificationService notificationService,
    AccountMailThrottle throttle,
    ILogger<ForgotPasswordModel> logger) : PageModel
{
    [BindProperty]
    public InputModel Input { get; set; } = new();

    public bool IsEmailConfigured => notificationService.IsEmailConfigured;

    public bool Submitted { get; private set; }

    public class InputModel
    {
        [Required(ErrorMessage = "請輸入 Email 電子郵件")]
        [EmailAddress(ErrorMessage = "請輸入有效的 Email 格式")]
        public string Email { get; set; } = string.Empty;
    }

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid || !IsEmailConfigured) return Page();

        // 不論帳號是否存在、是否超過次數，畫面都相同，避免被用來探測誰有帳號
        Submitted = true;

        var user = await userManager.FindByNameAsync(Input.Email.Trim());
        if (user == null) return Page();

        if (!throttle.TryAcquire(user.Id, AccountMail.PasswordReset))
        {
            logger.LogWarning("使用者 {UserId} 的重設密碼信超過次數限制，未寄送。", user.Id);
            return Page();
        }

        // 不等待寄送完成，否則回應時間會透露帳號是否存在；寄送失敗由 NotificationService 記錄
        var token = await userManager.GeneratePasswordResetTokenAsync(user);
        _ = Task.Run(() => notificationService.SendPasswordResetAsync(user, token));
        return Page();
    }
}
