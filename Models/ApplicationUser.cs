using Microsoft.AspNetCore.Identity;

namespace TeamSchedule.Models;

public class ApplicationUser : IdentityUser
{
    public string DisplayName { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    /// <summary>國定假日的預設狀態；null 表示比照當天星期的每週預設。</summary>
    public AvailabilityStatus? HolidayAvailabilityStatus { get; set; }
    public UserAccountStatus Status { get; set; } = UserAccountStatus.Active;
}
