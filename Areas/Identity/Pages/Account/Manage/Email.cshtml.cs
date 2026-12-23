using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TeamSchedule.Models;
using TeamSchedule.Services;

namespace TeamSchedule.Areas.Identity.Pages.Account.Manage;

public class EmailModel : PageModel
{
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly SignInManager<ApplicationUser> _signInManager;
    private readonly INotificationService _notificationService;
    private readonly EmailChangeService _emailChangeService;
    private readonly AccountMailThrottle _throttle;

    public EmailModel(
        UserManager<ApplicationUser> userManager,
        SignInManager<ApplicationUser> signInManager,
        INotificationService notificationService,
        EmailChangeService emailChangeService,
        AccountMailThrottle throttle)
    {
        _userManager = userManager;
        _signInManager = signInManager;
        _notificationService = notificationService;
        _emailChangeService = emailChangeService;
        _throttle = throttle;
    }

    private const string EmailInUseMessage = "更新 Email 失敗，該 Email 可能已被其他帳號使用。";

    public string Email { get; set; } = string.Empty;

    public bool IsEmailConfirmed { get; set; }

    [TempData]
    public string? StatusMessage { get; set; }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    public class InputModel
    {
        [Required(ErrorMessage = "請輸入新的 Email 電子郵件")]
        [EmailAddress(ErrorMessage = "請輸入有效的 Email 格式")]
        [Display(Name = "新 Email 電子郵件")]
        public string NewEmail { get; set; } = string.Empty;
    }

    private async Task LoadAsync(ApplicationUser user)
    {
        var email = await _userManager.GetEmailAsync(user);
        Email = email ?? string.Empty;
        Input = new InputModel { NewEmail = email ?? string.Empty };
        IsEmailConfirmed = await _userManager.IsEmailConfirmedAsync(user);
    }

    public async Task<IActionResult> OnGetAsync()
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null)
        {
            return NotFound($"無法載入使用者 ID '{_userManager.GetUserId(User)}'.");
        }

        await LoadAsync(user);
        return Page();
    }

    public async Task<IActionResult> OnPostChangeEmailAsync()
    {
        var user = await _userManager.GetUserAsync(User);
        if (user == null)
        {
            return NotFound($"無法載入使用者 ID '{_userManager.GetUserId(User)}'.");
        }

        if (!ModelState.IsValid)
        {
            await LoadAsync(user);
            return Page();
        }

        var email = await _userManager.GetEmailAsync(user);
        if (Input.NewEmail != email)
        {
            if (_notificationService.IsEmailConfigured)
            {
                if (await _userManager.FindByNameAsync(Input.NewEmail) is { } other && other.Id != user.Id)
                {
                    StatusMessage = EmailInUseMessage;
                    return RedirectToPage();
                }
                if (!_throttle.TryAcquire(user.Id, AccountMail.EmailConfirmation))
                {
                    StatusMessage = $"驗證信寄送次數過多，請於 {AccountMailThrottle.WindowMinutes} 分鐘後再試。";
                    return RedirectToPage();
                }

                var newEmail = Input.NewEmail;
                var token = await _userManager.GenerateChangeEmailTokenAsync(user, newEmail);
                _ = Task.Run(() => _notificationService.SendEmailChangeAsync(user, newEmail, token));
                StatusMessage = $"驗證信已寄到 {newEmail}，請在 {AccountLinks.EmailConfirmationHours} 小時內點選信中的連結，驗證後才會變更。";
                return RedirectToPage();
            }

            // 無法寄驗證信時直接變更
            if (!await _emailChangeService.ChangeAsync(user, Input.NewEmail))
            {
                StatusMessage = EmailInUseMessage;
                return RedirectToPage();
            }

            await _signInManager.RefreshSignInAsync(user);
            StatusMessage = "✅ Email 電子郵件與登入帳號已成功更新！";
            return RedirectToPage();
        }

        StatusMessage = "您的 Email 未做任何變更。";
        return RedirectToPage();
    }
}
