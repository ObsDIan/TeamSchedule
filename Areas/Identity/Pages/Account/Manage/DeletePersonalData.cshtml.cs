using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using TeamSchedule.Models;
using TeamSchedule.Services;
using TeamSchedule.ViewModels;

namespace TeamSchedule.Areas.Identity.Pages.Account.Manage;

public class DeletePersonalDataModel(
    UserManager<ApplicationUser> userManager,
    SignInManager<ApplicationUser> signInManager,
    IAccountDeletionService accountDeletionService,
    ITeamSettingsService teamSettingsService,
    ILogger<DeletePersonalDataModel> logger) : PageModel
{
    public AccountDeletionBlockers Blockers { get; private set; } = new([], []);

    [TempData]
    public string? StatusMessage { get; set; }

    public async Task<IActionResult> OnGetAsync()
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        return await ShowPageAsync(user);
    }

    public Task<IActionResult> OnPostTransferTeamAsync(long teamId, string? newOwnerId) =>
        ResolveAsync(
            userId => teamSettingsService.TransferTeamAsync(userId, teamId, newOwnerId ?? ""),
            "已轉移團隊擁有權。");

    public Task<IActionResult> OnPostDeleteTeamAsync(long teamId) =>
        ResolveAsync(
            userId => teamSettingsService.DeleteTeamAsync(userId, teamId),
            "已刪除團隊。");

    public Task<IActionResult> OnPostTransferActivitiesAsync() =>
        ResolveAsync(accountDeletionService.TransferCreatedActivitiesAsync, "已將活動轉移給各團隊的擁有者。");

    public async Task<IActionResult> OnPostDeleteAccountAsync(string? password)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        var passwordCheck = await signInManager.CheckPasswordSignInAsync(user, password ?? "", lockoutOnFailure: true);
        if (!passwordCheck.Succeeded)
        {
            ModelState.AddModelError(string.Empty, passwordCheck.IsLockedOut
                ? "密碼錯誤次數過多，請於 15 分鐘後再試。"
                : "密碼不正確，請重新輸入。");
            return await ShowPageAsync(user);
        }

        if (!await accountDeletionService.DeleteAccountAsync(user.Id))
        {
            ModelState.AddModelError(string.Empty, "帳號尚未刪除，請先處理名下的團隊與活動後再試。");
            return await ShowPageAsync(user);
        }

        await signInManager.SignOutAsync();
        logger.LogInformation("使用者已刪除自己的帳號。");
        return LocalRedirect("~/");
    }

    private async Task<IActionResult> ResolveAsync(Func<string, Task> action, string successMessage)
    {
        var user = await userManager.GetUserAsync(User);
        if (user == null) return Challenge();

        try
        {
            await action(user.Id);
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (InvalidOperationException ex)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            return await ShowPageAsync(user);
        }

        StatusMessage = successMessage;
        return RedirectToPage();
    }

    private async Task<IActionResult> ShowPageAsync(ApplicationUser user)
    {
        Blockers = await accountDeletionService.GetBlockersAsync(user.Id);
        return Page();
    }
}
