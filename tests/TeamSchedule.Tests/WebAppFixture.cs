using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TeamSchedule.Data;
using TeamSchedule.Services;

namespace TeamSchedule.Tests;

/// <summary>啟動完整網站並連到暫用的 SQL Server 資料庫；啟動時會套用所有 migrations。</summary>
public sealed class WebAppFixture : IAsyncLifetime
{
    private const string Password = "abc123";

    private SqlServerDatabase? _database;
    private WebApplicationFactory<Program>? _factory;

    public WebApplicationFactory<Program> App => _factory ?? throw new InvalidOperationException("網站尚未啟動。");

    /// <summary>網站啟動後改用其他連線，用來模擬資料庫沒有回應。</summary>
    public string? ConnectionStringOverride { get; set; }

    public Task InitializeAsync()
    {
        // 沒有 SQL Server 時測試會略過，不需啟動網站
        if (SqlServerDatabase.ServerConnectionString == null) return Task.CompletedTask;

        _database = new SqlServerDatabase();
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            // 不使用 Development，避免讀到開發者的 User Secrets
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:DefaultConnection", _database.ConnectionString);
            builder.ConfigureTestServices(services =>
            {
                // 再次指定連線，確保任何設定來源都不會讓測試連到真正的資料庫
                services.AddDbContext<ApplicationDbContext>(options => options.UseSqlServer(ConnectionStringOverride ?? _database.ConnectionString));
                services.AddSingleton<INotificationService, FakeNotificationService>();
            });
        });
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        if (_factory != null) await _factory.DisposeAsync();
        if (_database != null) await _database.DisposeAsync();
    }

    public async Task<T> UseAsync<TService, T>(Func<TService, Task<T>> action) where TService : notnull
    {
        await using var scope = App.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<TService>());
    }

    public Task UseAsync<TService>(Func<TService, Task> action) where TService : notnull =>
        UseAsync<TService, bool>(async service => { await action(service); return true; });

    public FakeNotificationService Notifications =>
        (FakeNotificationService)App.Services.GetRequiredService<INotificationService>();

    public Task<T> QueryAsync<T>(Func<ApplicationDbContext, Task<T>> query) => UseAsync(query);

    /// <summary>各自保有 Cookie 的瀏覽器連線。</summary>
    public HttpClient CreateBrowser() =>
        App.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });

    /// <summary>送出註冊表單，尚未驗證 Email；傳回最後停留的頁面。</summary>
    public async Task<(string Path, string Html)> SubmitRegistrationAsync(HttpClient browser, string name)
    {
        var (response, html) = await PostAsync(browser, "/Identity/Account/Register", new()
        {
            ["Input.DisplayName"] = name,
            ["Input.Email"] = $"{name}@example.com",
            ["Input.Password"] = Password,
            ["Input.ConfirmPassword"] = Password
        });
        return (response.RequestMessage!.RequestUri!.AbsolutePath, html);
    }

    /// <summary>註冊、直接標示為已驗證並登入，傳回登入後的連線與使用者 ID。</summary>
    public async Task<(HttpClient Browser, string UserId)> RegisterAsync(string name)
    {
        var browser = CreateBrowser();
        await SubmitRegistrationAsync(browser, name);
        await QueryAsync(c => c.Users.Where(u => u.UserName == $"{name}@example.com")
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.EmailConfirmed, true)));
        await PostAsync(browser, "/Identity/Account/Login", new()
        {
            ["Input.Email"] = $"{name}@example.com",
            ["Input.Password"] = Password
        });
        return (browser, await QueryAsync(c => c.Users.Where(u => u.Email == $"{name}@example.com").Select(u => u.Id).SingleAsync()));
    }

    /// <summary>以新的連線嘗試登入，傳回最後停留的頁面。</summary>
    public async Task<(string Path, string Html)> LoginAsync(string name, string password = Password)
    {
        using var browser = CreateBrowser();
        var (response, html) = await PostAsync(browser, "/Identity/Account/Login", new()
        {
            ["Input.Email"] = $"{name}@example.com",
            ["Input.Password"] = password
        });
        return (response.RequestMessage!.RequestUri!.AbsolutePath, html);
    }

    /// <summary>先開啟表單頁取得防偽權杖，再送出表單。</summary>
    public static async Task<(HttpResponseMessage Response, string Html)> PostAsync(HttpClient browser, string path, Dictionary<string, string> fields, string? action = null)
    {
        var form = await browser.GetStringAsync(path);
        fields["__RequestVerificationToken"] = Regex.Match(form, "__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
        var response = await browser.PostAsync(action ?? path, new FormUrlEncodedContent(fields));
        return (response, WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync()));
    }
}
