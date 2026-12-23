using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using TeamSchedule.Data;
using TeamSchedule.Models;

namespace TeamSchedule.Services;

/// <summary>Email 同時是登入帳號，兩者必須一起變更。</summary>
public class EmailChangeService(ApplicationDbContext context, UserManager<ApplicationUser> userManager)
{
    /// <summary>變更並標示為已驗證；Email 已被使用時不做任何變更並傳回 false。</summary>
    public Task<bool> ChangeAsync(ApplicationUser user, string newEmail) =>
        // 失敗時需要復原，因此不使用一律提交的 ExecuteInTransactionAsync
        context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await context.Database.BeginTransactionAsync();

            // 斷線重做時，記憶體中的資料與復原後的資料庫不同，需重新讀取
            await context.Entry(user).ReloadAsync();

            // 登入帳號不可重複，需先更新
            var result = await userManager.SetUserNameAsync(user, newEmail);
            if (!result.Succeeded) return false;

            // 變更登入帳號會使先前的權杖失效，因此重新產生
            var token = await userManager.GenerateChangeEmailTokenAsync(user, newEmail);
            result = await userManager.ChangeEmailAsync(user, newEmail, token);
            if (!result.Succeeded) return false;

            await transaction.CommitAsync();
            return true;
        });
}
