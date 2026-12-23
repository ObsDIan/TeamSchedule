using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TeamSchedule.Areas.Identity.Pages.Account.Manage;
using TeamSchedule.Models;
using TeamSchedule.Services;

namespace TeamSchedule.Areas.Identity.Pages.Account;

/// <summary>與註冊驗證相同，按下確認才會變更。</summary>
public class ConfirmEmailChangeModel(
    UserManager<ApplicationUser> userManager,
    SignInManager<ApplicationUser> signInManager,
    EmailChangeService emailChangeService) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public string? UserId { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Email { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Code { get; set; }

    public bool IsLinkValid { get; private set; }

    public string? CurrentEmail { get; private set; }

    public async Task OnGetAsync()
    {
        await FindUserByLinkAsync();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (await FindUserByLinkAsync() is not { } user) return Page();

        if (!await emailChangeService.ChangeAsync(user, Email!))
        {
            ModelState.AddModelError(string.Empty, "這個 Email 已被其他帳號使用，無法變更。");
            return Page();
        }

        if (userManager.GetUserId(User) == user.Id)
        {
            await signInManager.RefreshSignInAsync(user);
            TempData[nameof(EmailModel.StatusMessage)] = "✅ Email 電子郵件與登入帳號已成功更新！";
            return RedirectToPage("./Manage/Email");
        }

        TempData[nameof(LoginModel.SuccessMessage)] = "Email 已變更，請以新的 Email 登入。";
        return RedirectToPage("./Login");
    }

    private async Task<ApplicationUser?> FindUserByLinkAsync()
    {
        AccountLinks.ProtectResponse(Response);

        if (string.IsNullOrEmpty(UserId) || string.IsNullOrEmpty(Email) || AccountLinks.Decode(Code) is not { } token) return null;

        var user = await userManager.FindByIdAsync(UserId);
        if (user == null || !await userManager.VerifyUserTokenAsync(user,
                userManager.Options.Tokens.ChangeEmailTokenProvider,
                UserManager<ApplicationUser>.GetChangeEmailTokenPurpose(Email), token))
        {
            return null;
        }

        IsLinkValid = true;
        CurrentEmail = user.Email;
        return user;
    }
}
