using Microsoft.AspNetCore.Mvc.RazorPages;

namespace TeamSchedule.Areas.Identity.Pages.Account;

/// <summary>
/// 取代 Identity 內建的同名頁面。內建頁在未註冊 IEmailSender 時，會對任何人顯示指定 Email 的驗證連結，不可移除。
/// </summary>
public class RegisterConfirmationModel : PageModel;
