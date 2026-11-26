using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CleanArchCqrs.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddMigrationPreflightProbe : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ProbeCleaned",
                table: "StorageMigrationJobs",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ProbeKey",
                table: "StorageMigrationJobs",
                type: "longtext",
                nullable: false)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<bool>(
                name: "ProbeVerified",
                table: "StorageMigrationJobs",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ProbeCleaned",
                table: "StorageMigrationJobs");

            migrationBuilder.DropColumn(
                name: "ProbeKey",
                table: "StorageMigrationJobs");

            migrationBuilder.DropColumn(
                name: "ProbeVerified",
                table: "StorageMigrationJobs");
        }
    }
}
