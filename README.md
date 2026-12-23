# TeamSchedule

[![CI](https://github.com/ObsDIan/TeamSchedule/actions/workflows/ci.yml/badge.svg)](https://github.com/ObsDIan/TeamSchedule/actions/workflows/ci.yml)

TeamSchedule 是以 ASP.NET Core MVC 建立的團隊時間協調工具。成員可以設定每週預設狀態與單日例外、建立候選活動時段、共同投票，並將定案活動匯出為 ICS 行事曆。

## 主要功能

- ASP.NET Core Identity 帳號註冊、登入與個人資料管理
- 個人每週可用狀態與日期覆寫
- 團隊建立、邀請碼與成員管理
- 活動候選日期／時段、成員投票與活動定案
- 團隊月曆與可用比例視覺化
- 月曆標示臺灣國定假日與補班日（目前收錄 2025～2027 年，資料位於 `Data/taiwan-holidays.json`）
- Email 通知（新活動、投票提醒、定案與取消）與 ICS 行事曆匯出
- 深色模式與行動版介面
- `/health` 健康檢查端點（包含資料庫連線）

## 技術

- .NET 10 / ASP.NET Core MVC
- Entity Framework Core 10
- ASP.NET Core Identity
- SQL Server / LocalDB
- Razor、Bootstrap、JavaScript

## 本機啟動

需求：.NET 10 SDK 與 SQL Server LocalDB，或可用的 SQL Server 執行個體。

```powershell
git clone https://github.com/ObsDIan/TeamSchedule.git
cd TeamSchedule
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Server=(localdb)\MSSQLLocalDB;Database=TeamSchedule;Trusted_Connection=True;MultipleActiveResultSets=true"
dotnet run
```

`appsettings.json` 中的連線字串沒有密碼，無法直接使用，需先以 User Secrets 設定自己的連線字串；上例使用 LocalDB，也可以改成其他 SQL Server。程式啟動時會自動建立資料庫並套用尚未執行的 EF Core migrations；若套用失敗，程式會記錄錯誤並停止啟動。

## Production 設定

Production 不在版本庫保存連線字串或通知憑證。請使用環境變數或部署平台的 Secret 設定：

```text
ConnectionStrings__DefaultConnection
SiteUrl
Smtp__Host
Smtp__Port
Smtp__UserName
Smtp__Password
Smtp__From
Smtp__EnableSsl
```

資料庫短暫斷線時會自動重試，最多約一分鐘；`/health` 超過 10 秒連不上資料庫即回報異常。

本機開發可使用 User Secrets：

```powershell
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "YOUR_CONNECTION_STRING"
dotnet user-secrets set "Smtp:Host" "smtp.example.com"
dotnet user-secrets set "Smtp:Port" "587"
dotnet user-secrets set "Smtp:UserName" "your-account@example.com"
dotnet user-secrets set "Smtp:Password" "APP_PASSWORD"
dotnet user-secrets set "Smtp:From" "your-account@example.com"
dotnet user-secrets set "Smtp:EnableSsl" "true"
dotnet user-secrets set "SiteUrl" "https://your-domain.example"
```

未設定完整 SMTP 資料時，系統會略過 Email 通知，核心排程功能仍可使用；忘記密碼頁會提示無法寄信，註冊與修改 Email 則不經驗證直接生效。設定 SMTP 後，新帳號需先點選驗證信才能登入，修改 Email 也需驗證新信箱。信中的連結以 `SiteUrl` 組成，正式環境務必設定。SMTP 使用 STARTTLS（通常為連接埠 587），不支援 465。

## 驗證

```powershell
dotnet restore
dotnet build --configuration Release --no-restore
dotnet test --configuration Release --no-build
```

Pull Request 與 `master` 更新時，GitHub Actions 會自動執行 Release build 與測試。多數測試使用 SQLite 記憶體資料庫；migration、登入鎖定與邀請碼限制的測試需要 SQL Server，Windows 上預設使用 LocalDB，其他環境以環境變數 `TEST_SQLSERVER` 指定連線字串，未指定則略過。這些測試只會使用自行建立的 `TeamScheduleTest_*` 資料庫，結束後刪除。

## 專案文件

- [開發進度](PROJECT_PROGRESS.md)
- [AI 開發交接文件](AI開發交接文件.md)
- [系統設計大綱](團隊共同時間協調網站_設計大綱.md)
- [前端設計規範](前端色彩與深淺色模式_AI設計規範.md)

## 安全提醒

- Production 必須使用 HTTPS 並透過環境變數或 Secret 管理敏感設定。
- 部署前應確認資料庫 migrations 已備份並可回復。
- 邀請碼與使用者資料屬敏感資訊，不應寫入 log 或公開文件。
