using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TeamSchedule.Data;

namespace TeamSchedule.Tests;

/// <summary>需要 SQL Server 的測試；沒有可用的伺服器時略過。</summary>
public sealed class SqlServerFactAttribute : FactAttribute
{
    public SqlServerFactAttribute()
    {
        if (SqlServerDatabase.ServerConnectionString == null)
        {
            Skip = $"未設定環境變數 {SqlServerDatabase.EnvironmentVariable}，略過 SQL Server 測試。";
        }
    }
}

/// <summary>隨機命名的暫用資料庫，結束時刪除；不會使用網站設定的資料庫。</summary>
public sealed class SqlServerDatabase : IAsyncDisposable
{
    public const string EnvironmentVariable = "TEST_SQLSERVER";

    /// <summary>優先使用環境變數，Windows 上預設使用 LocalDB。</summary>
    public static string? ServerConnectionString { get; } =
        Environment.GetEnvironmentVariable(EnvironmentVariable) is { Length: > 0 } configured ? configured
        : OperatingSystem.IsWindows() ? @"Server=(localdb)\mssqllocaldb;Trusted_Connection=True"
        : null;

    public string ConnectionString { get; } = new SqlConnectionStringBuilder(ServerConnectionString)
    {
        InitialCatalog = $"TeamScheduleTest_{Guid.NewGuid():N}",
        TrustServerCertificate = true,
        Pooling = false
    }.ConnectionString;

    // 網站的 AddDefaultIdentity 會設定此長度並影響資料表結構，需一致才能與 migrations 比對
    private static readonly IServiceProvider IdentityServices = new ServiceCollection()
        .Configure<IdentityOptions>(options => options.Stores.MaxLengthForKeys = 128)
        .BuildServiceProvider();

    public ApplicationDbContext CreateContext() => CreateContext(ConnectionString);

    public static ApplicationDbContext CreateContext(string connectionString) =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer(connectionString)
            .UseApplicationServiceProvider(IdentityServices)
            .Options);

    public async ValueTask DisposeAsync()
    {
        await using var context = CreateContext();
        await context.Database.EnsureDeletedAsync();
    }
}
