using System.Threading.RateLimiting;

namespace TeamSchedule.Services;

/// <summary>限制每個帳號的重設信數量，避免有人用來對他人信箱灌信。</summary>
public sealed class PasswordResetThrottle : IDisposable
{
    public const int LinkLifetimeHours = 1;
    public const int MaxMails = 3;
    public const int WindowMinutes = 15;

    private readonly PartitionedRateLimiter<string> _limiter = PartitionedRateLimiter.Create<string, string>(userId =>
        RateLimitPartition.GetFixedWindowLimiter(userId, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = MaxMails,
            Window = TimeSpan.FromMinutes(WindowMinutes)
        }));

    public bool TryAcquire(string userId)
    {
        using var lease = _limiter.AttemptAcquire(userId);
        return lease.IsAcquired;
    }

    public void Dispose() => _limiter.Dispose();
}
