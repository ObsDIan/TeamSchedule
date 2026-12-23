using System.ComponentModel.DataAnnotations;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.WebUtilities;
using TeamSchedule.Models;

namespace TeamSchedule.Areas.Identity.Pages.Account;

public class ResetPasswordModel(
    UserManager<ApplicationUser> userManager,
    ILogger<ResetPasswordModel> logger) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public string? UserId { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Code { get; set; }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    public bool IsLinkValid { get; private set; }

    public class InputModel
    {
        [Required(ErrorMessage = "請輸入新密碼")]
        [StringLength(100, ErrorMessage = "{0} 長度必須至少為 {2} 個字元", MinimumLength = 6)]
        [DataType(DataType.Password)]
        [Display(Name = "新密碼")]
        public string Password { get; set; } = string.Empty;

        [DataType(DataType.Password)]
        [Display(Name = "確認新密碼")]
        [Compare("Password", ErrorMessage = "新密碼與確認密碼不相符")]
        public string ConfirmPassword { get; set; } = string.Empty;
    }

    public async Task OnGetAsync()
    {
        await FindUserByLinkAsync();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (await FindUserByLinkAsync() is not var (user, token) || !ModelState.IsValid) return Page();

        var result = await userManager.ResetPasswordAsync(user, token, Input.Password);
        if (!result.Succeeded)
        {
            foreach (var error in result.Errors)
            {
                ModelState.AddModelError(string.Empty, error.Description);
            }
            return Page();
        }

        // 能收到信即證明是本人，解除因輸錯密碼造成的鎖定
        await userManager.SetLockoutEndDateAsync(user, null);
        await userManager.ResetAccessFailedCountAsync(user);
        logger.LogInformation("使用者 {UserId} 已透過 Email 重設密碼。", user.Id);

        TempData[nameof(LoginModel.SuccessMessage)] = "密碼已重設，請以新密碼登入。";
        return RedirectToPage("./Login");
    }

    /// <summary>連結無效、過期或已使用過時傳回 null。</summary>
    private async Task<(ApplicationUser User, string Token)?> FindUserByLinkAsync()
    {
        // 網址含有重設權杖，不可隨 Referer 傳給外部資源或留在快取
        Response.Headers["Referrer-Policy"] = "no-referrer";
        Response.Headers.CacheControl = "no-store";

        if (string.IsNullOrEmpty(UserId) || string.IsNullOrEmpty(Code)) return null;

        string token;
        try
        {
            token = Encoding.UTF8.GetString(WebEncoders.Base64UrlDecode(Code));
        }
        catch (FormatException)
        {
            return null;
        }

        var user = await userManager.FindByIdAsync(UserId);
        if (user == null || !await userManager.VerifyUserTokenAsync(user,
                userManager.Options.Tokens.PasswordResetTokenProvider,
                UserManager<ApplicationUser>.ResetPasswordTokenPurpose, token))
        {
            return null;
        }

        IsLinkValid = true;
        return (user, token);
    }
}
