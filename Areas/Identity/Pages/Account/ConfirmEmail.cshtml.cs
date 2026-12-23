using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TeamSchedule.Models;
using TeamSchedule.Services;

namespace TeamSchedule.Areas.Identity.Pages.Account;

/// <summary>開啟連結只顯示確認按鈕，按下才生效；郵件防護軟體會自動開啟信中連結，不能視為本人確認。</summary>
public class ConfirmEmailModel(UserManager<ApplicationUser> userManager) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public string? UserId { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Code { get; set; }

    public string? Email { get; private set; }

    public async Task OnGetAsync()
    {
        await FindUserByLinkAsync();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (await FindUserByLinkAsync() is not var (user, token)) return Page();

        var result = await userManager.ConfirmEmailAsync(user, token);
        if (!result.Succeeded)
        {
            Email = null;
            return Page();
        }

        TempData[nameof(LoginModel.SuccessMessage)] = "Email 驗證完成，請登入。";
        return RedirectToPage("./Login");
    }

    private async Task<(ApplicationUser User, string Token)?> FindUserByLinkAsync()
    {
        AccountLinks.ProtectResponse(Response);

        if (string.IsNullOrEmpty(UserId) || AccountLinks.Decode(Code) is not { } token) return null;

        var user = await userManager.FindByIdAsync(UserId);
        if (user == null || !await userManager.VerifyUserTokenAsync(user,
                userManager.Options.Tokens.EmailConfirmationTokenProvider,
                UserManager<ApplicationUser>.ConfirmEmailTokenPurpose, token))
        {
            return null;
        }

        Email = user.Email;
        return (user, token);
    }
}
