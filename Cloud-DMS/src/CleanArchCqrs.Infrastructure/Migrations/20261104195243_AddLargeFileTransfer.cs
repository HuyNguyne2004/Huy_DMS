using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CleanArchCqrs.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddLargeFileTransfer : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "AllowUnscannedLargeFileDownload",
                table: "Tenants",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "AbsoluteExpiresAt",
                table: "FileUploadSessions",
                type: "datetime(6)",
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)));

            migrationBuilder.AddColumn<string>(
                name: "ChecksumAlgorithm",
                table: "FileUploadSessions",
                type: "longtext",
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<bool>(
                name: "IsLargeFile",
                table: "FileUploadSessions",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LastActivityAt",
                table: "FileUploadSessions",
                type: "datetime(6)",
                nullable: false,
                defaultValue: new DateTimeOffset(new DateTime(1, 1, 1, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)));

            migrationBuilder.AddColumn<int>(
                name: "PartSizeBytes",
                table: "FileUploadSessions",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ProviderSessionExpiresAt",
                table: "FileUploadSessions",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ReportedUploadedBytes",
                table: "FileUploadSessions",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<int>(
                name: "TotalParts",
                table: "FileUploadSessions",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "ProviderNameOutOfSync",
                table: "FileEntries",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            // Backfill existing rows: LastActivityAt = CreatedAt, AbsoluteExpiresAt = ExpiresAt
            migrationBuilder.Sql(
                "UPDATE `FileUploadSessions` SET `LastActivityAt` = `CreatedAt`, `AbsoluteExpiresAt` = `ExpiresAt`");

            // Backfill existing tenants: AllowUnscannedLargeFileDownload = true
            migrationBuilder.Sql(
                "UPDATE `Tenants` SET `AllowUnscannedLargeFileDownload` = 1");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AllowUnscannedLargeFileDownload",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "AbsoluteExpiresAt",
                table: "FileUploadSessions");

            migrationBuilder.DropColumn(
                name: "ChecksumAlgorithm",
                table: "FileUploadSessions");

            migrationBuilder.DropColumn(
                name: "IsLargeFile",
                table: "FileUploadSessions");

            migrationBuilder.DropColumn(
                name: "LastActivityAt",
                table: "FileUploadSessions");

            migrationBuilder.DropColumn(
                name: "PartSizeBytes",
                table: "FileUploadSessions");

            migrationBuilder.DropColumn(
                name: "ProviderSessionExpiresAt",
                table: "FileUploadSessions");

            migrationBuilder.DropColumn(
                name: "ReportedUploadedBytes",
                table: "FileUploadSessions");

            migrationBuilder.DropColumn(
                name: "TotalParts",
                table: "FileUploadSessions");

            migrationBuilder.DropColumn(
                name: "ProviderNameOutOfSync",
                table: "FileEntries");
        }
    }
}
