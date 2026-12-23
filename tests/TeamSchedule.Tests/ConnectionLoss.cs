using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;

namespace TeamSchedule.Tests;

public enum LossPoint
{
    /// <summary>提交前斷線，資料庫會復原。</summary>
    BeforeCommit,

    /// <summary>已提交，但網站沒有收到結果。</summary>
    AfterCommit
}

public sealed class ConnectionLostException() : Exception("模擬資料庫斷線");

/// <summary>在下一次提交交易時模擬一次斷線。</summary>
public sealed class ConnectionLoss : DbTransactionInterceptor
{
    private LossPoint? _next;

    public int Count { get; private set; }

    public void At(LossPoint point) => _next = point;

    public override ValueTask<InterceptionResult> TransactionCommittingAsync(
        DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
    {
        ThrowIf(LossPoint.BeforeCommit);
        return ValueTask.FromResult(result);
    }

    public override Task TransactionCommittedAsync(
        DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        ThrowIf(LossPoint.AfterCommit);
        return Task.CompletedTask;
    }

    private void ThrowIf(LossPoint point)
    {
        if (_next != point) return;
        _next = null;
        Count++;
        throw new ConnectionLostException();
    }
}

/// <summary>與正式網站一樣會重試的策略；交易若沒有整段包在策略中，EF Core 會直接拒絕執行。</summary>
public sealed class RetryOnConnectionLoss(ExecutionStrategyDependencies dependencies)
    : ExecutionStrategy(dependencies, maxRetryCount: 2, maxRetryDelay: TimeSpan.FromMilliseconds(1))
{
    protected override bool ShouldRetryOn(Exception exception) => exception is ConnectionLostException;
}
