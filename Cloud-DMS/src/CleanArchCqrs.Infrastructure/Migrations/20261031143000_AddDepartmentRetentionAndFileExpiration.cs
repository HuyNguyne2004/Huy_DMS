using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CleanArchCqrs.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddDepartmentRetentionAndFileExpiration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "RetentionDays",
                table: "Departments",
                type: "int",
                nullable: false,
                defaultValue: 30);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ExpiresAt",
                table: "FileEntries",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ExpiryWarningSentAt",
                table: "FileEntries",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_FileEntries_RetentionCheck",
                table: "FileEntries",
                columns: new[] { "TenantId", "Lifecycle", "ExpiresAt", "ExpiryWarningSentAt" });

            migrationBuilder.CreateIndex(
                name: "IX_FileEntries_MyRetentionCheck",
                table: "FileEntries",
                columns: new[] { "TenantId", "OwnerId", "Lifecycle", "ExpiresAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_FileEntries_RetentionCheck",
                table: "FileEntries");

            migrationBuilder.DropIndex(
                name: "IX_FileEntries_MyRetentionCheck",
                table: "FileEntries");

            migrationBuilder.DropColumn(
                name: "RetentionDays",
                table: "Departments");

            migrationBuilder.DropColumn(
                name: "ExpiresAt",
                table: "FileEntries");

            migrationBuilder.DropColumn(
                name: "ExpiryWarningSentAt",
                table: "FileEntries");
        }
    }
}

