using Microsoft.AspNetCore.Identity;
using TeamSchedule.Data;
using TeamSchedule.Models;

namespace TeamSchedule.Services;

/// <summary>Email 同時是登入帳號，兩者必須一起變更。</summary>
public class EmailChangeService(ApplicationDbContext context, UserManager<ApplicationUser> userManager)
{
    /// <summary>變更並標示為已驗證；Email 已被使用時不做任何變更並傳回 false。</summary>
    public async Task<bool> ChangeAsync(ApplicationUser user, string newEmail)
    {
        await using var transaction = await context.Database.BeginTransactionAsync();

        // 登入帳號不可重複，需先更新
        var result = await userManager.SetUserNameAsync(user, newEmail);
        if (!result.Succeeded) return false;

        // 變更登入帳號會使先前的權杖失效，因此重新產生
        var token = await userManager.GenerateChangeEmailTokenAsync(user, newEmail);
        result = await userManager.ChangeEmailAsync(user, newEmail, token);
        if (!result.Succeeded) return false;

        await transaction.CommitAsync();
        return true;
    }
}
