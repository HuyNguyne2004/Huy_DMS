using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CleanArchCqrs.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddExternalStorageFolderIds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ExternalStorageFolderId",
                table: "Users",
                type: "varchar(512)",
                maxLength: 512,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "ExternalStorageFolderId",
                table: "Tenants",
                type: "varchar(512)",
                maxLength: 512,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<string>(
                name: "ExternalStorageFolderId",
                table: "Departments",
                type: "varchar(512)",
                maxLength: 512,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_Users_ProvisioningState",
                table: "Users",
                column: "ProvisioningState");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Users_ProvisioningState",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "ExternalStorageFolderId",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "ExternalStorageFolderId",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "ExternalStorageFolderId",
                table: "Departments");
        }
    }
}
