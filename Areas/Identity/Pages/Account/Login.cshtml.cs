using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TeamSchedule.Models;

namespace TeamSchedule.Areas.Identity.Pages.Account;

public class LoginModel : PageModel
{
    private readonly SignInManager<ApplicationUser> _signInManager;
    private readonly ILogger<LoginModel> _logger;

    public LoginModel(SignInManager<ApplicationUser> signInManager, ILogger<LoginModel> logger)
    {
        _signInManager = signInManager;
        _logger = logger;
    }

    private const string InvalidLoginMessage = "帳號或密碼輸入錯誤，請重新確認。";
    private const string LockedOutMessage = "登入失敗次數過多，帳號已暫時鎖定，請於 15 分鐘後再試，或使用「忘記密碼」重設。";

    /// <summary>密碼正確但 Email 尚未驗證，顯示重寄驗證信的連結。</summary>
    public bool NeedsConfirmation { get; private set; }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    public IList<AuthenticationScheme> ExternalLogins { get; set; } = new List<AuthenticationScheme>();

    public string? ReturnUrl { get; set; }

    [TempData]
    public string? ErrorMessage { get; set; }

    [TempData]
    public string? SuccessMessage { get; set; }

    public class InputModel
    {
        [Required(ErrorMessage = "請輸入 Email 電子郵件")]
        [EmailAddress(ErrorMessage = "請輸入有效的 Email 格式")]
        public string Email { get; set; } = string.Empty;

        [Required(ErrorMessage = "請輸入密碼")]
        [DataType(DataType.Password)]
        public string Password { get; set; } = string.Empty;

        [Display(Name = "記住我的登入狀態")]
        public bool RememberMe { get; set; }
    }

    public async Task OnGetAsync(string? returnUrl = null)
    {
        if (!string.IsNullOrEmpty(ErrorMessage))
        {
            ModelState.AddModelError(string.Empty, ErrorMessage);
        }

        returnUrl ??= Url.Content("~/");

        await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);

        ExternalLogins = (await _signInManager.GetExternalAuthenticationSchemesAsync()).ToList();

        ReturnUrl = returnUrl;
    }

    public async Task<IActionResult> OnPostAsync(string? returnUrl = null)
    {
        returnUrl ??= Url.Content("~/");

        ExternalLogins = (await _signInManager.GetExternalAuthenticationSchemesAsync()).ToList();

        if (ModelState.IsValid)
        {
            var result = await _signInManager.PasswordSignInAsync(Input.Email, Input.Password, Input.RememberMe, lockoutOnFailure: true);
            if (result.Succeeded)
            {
                _logger.LogInformation("使用者已成功登入。");
                return LocalRedirect(returnUrl);
            }
            if (result.IsLockedOut)
            {
                _logger.LogWarning("帳號已被鎖定。");
                ModelState.AddModelError(string.Empty, LockedOutMessage);
                return Page();
            }
            if (result.IsNotAllowed) return await HandleUnconfirmedAsync();

            ModelState.AddModelError(string.Empty, InvalidLoginMessage);
            return Page();
        }

        return Page();
    }

    /// <summary>
    /// SignInManager 遇到未驗證的帳號不會檢查密碼，需自行檢查並計入失敗次數，
    /// 避免不知道密碼的人得知帳號存在或無限制地猜密碼。
    /// </summary>
    private async Task<IActionResult> HandleUnconfirmedAsync()
    {
        var userManager = _signInManager.UserManager;
        var user = await userManager.FindByNameAsync(Input.Email);
        if (user != null && !await userManager.IsLockedOutAsync(user))
        {
            if (await userManager.CheckPasswordAsync(user, Input.Password))
            {
                NeedsConfirmation = true;
                return Page();
            }
            await userManager.AccessFailedAsync(user);
        }

        var isLockedOut = user != null && await userManager.IsLockedOutAsync(user);
        ModelState.AddModelError(string.Empty, isLockedOut ? LockedOutMessage : InvalidLoginMessage);
        return Page();
    }
}
