using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TeamSchedule.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddHolidayAvailabilityStatus : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "HolidayAvailabilityStatus",
                table: "AspNetUsers",
                type: "int",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "HolidayAvailabilityStatus",
                table: "AspNetUsers");
        }
    }
}
