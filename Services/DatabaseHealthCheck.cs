using Microsoft.Extensions.Diagnostics.HealthChecks;
using TeamSchedule.Data;

namespace TeamSchedule.Services;

public class DatabaseHealthCheck(ApplicationDbContext context) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext healthCheckContext,
        CancellationToken cancellationToken = default)
    {
        return await context.Database.CanConnectAsync(cancellationToken)
            ? HealthCheckResult.Healthy()
            : new HealthCheckResult(healthCheckContext.Registration.FailureStatus, "無法連線至資料庫。");
    }
}
