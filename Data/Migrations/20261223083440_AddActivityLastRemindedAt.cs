using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TeamSchedule.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddActivityLastRemindedAt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "LastRemindedAt",
                table: "TeamActivities",
                type: "datetime2",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LastRemindedAt",
                table: "TeamActivities");
        }
    }
}
