using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TeamSchedule.Data.Migrations
{
    /// <inheritdoc />
    public partial class ConfirmExistingEmails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // 啟用 Email 驗證前註冊的帳號從未經過驗證，一律視為已驗證，否則會全部無法登入
            migrationBuilder.Sql("UPDATE AspNetUsers SET EmailConfirmed = 1 WHERE EmailConfirmed = 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // 無法得知哪些帳號原本未驗證，且舊版程式不使用此欄位，不需還原
        }
    }
}
