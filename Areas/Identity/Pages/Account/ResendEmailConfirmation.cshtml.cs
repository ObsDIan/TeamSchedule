using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TeamSchedule.Models;
using TeamSchedule.Services;

namespace TeamSchedule.Areas.Identity.Pages.Account;

public class ResendEmailConfirmationModel(
    UserManager<ApplicationUser> userManager,
    INotificationService notificationService,
    AccountMailThrottle throttle) : PageModel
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

        // 與忘記密碼相同：畫面與回應時間都不透露帳號是否存在或已驗證
        Submitted = true;

        var user = await userManager.FindByNameAsync(Input.Email.Trim());
        if (user is { EmailConfirmed: false } && throttle.TryAcquire(user.Id, AccountMail.EmailConfirmation))
        {
            var token = await userManager.GenerateEmailConfirmationTokenAsync(user);
            _ = Task.Run(() => notificationService.SendEmailConfirmationAsync(user, token));
        }
        return Page();
    }
}
