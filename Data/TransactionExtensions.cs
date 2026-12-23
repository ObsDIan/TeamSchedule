using Microsoft.EntityFrameworkCore;

namespace TeamSchedule.Data;

public static class TransactionExtensions
{
    /// <summary>
    /// 在交易中執行；資料庫短暫斷線時會復原並整段重做。
    /// operation 可能執行多次，甚至在前一次其實已提交後再執行，因此重做的結果必須相同，寄信等動作也要放在外面。
    /// </summary>
    public static Task ExecuteInTransactionAsync(this ApplicationDbContext context, Func<Task> operation) =>
        context.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await context.Database.BeginTransactionAsync();
            await operation();
            await transaction.CommitAsync();
        });
}
