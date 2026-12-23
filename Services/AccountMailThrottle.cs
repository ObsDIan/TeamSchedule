using System.Threading.RateLimiting;

namespace TeamSchedule.Services;

public enum AccountMail
{
    PasswordReset,
    EmailConfirmation
}

/// <summary>限制每個帳號各類帳號信的數量，避免有人用來對他人信箱灌信。</summary>
public sealed class AccountMailThrottle : IDisposable
{
    public const int MaxMails = 3;
    public const int WindowMinutes = 15;

    private readonly PartitionedRateLimiter<(string, AccountMail)> _limiter =
        PartitionedRateLimiter.Create<(string, AccountMail), (string, AccountMail)>(key =>
            RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = MaxMails,
                Window = TimeSpan.FromMinutes(WindowMinutes)
            }));

    public bool TryAcquire(string userId, AccountMail kind)
    {
        using var lease = _limiter.AttemptAcquire((userId, kind));
        return lease.IsAcquired;
    }

    public void Dispose() => _limiter.Dispose();
}
