using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CleanArchCqrs.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class DropSingleProviderColumns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Tenants_StorageProviders_StorageProviderId",
                table: "Tenants");

            migrationBuilder.DropIndex(
                name: "IX_Tenants_StorageProviderId",
                table: "Tenants");

            migrationBuilder.DropIndex(
                name: "IX_Folders_CloudFolderId",
                table: "Folders");

            migrationBuilder.DropColumn(
                name: "ExternalStorageFolderId",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "ExternalStorageFolderId",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "StorageProviderId",
                table: "Tenants");

            migrationBuilder.DropColumn(
                name: "CloudFolderId",
                table: "Folders");

            migrationBuilder.DropColumn(
                name: "ExternalStorageFolderId",
                table: "Departments");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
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

            migrationBuilder.AddColumn<Guid>(
                name: "StorageProviderId",
                table: "Tenants",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.AddColumn<string>(
                name: "CloudFolderId",
                table: "Folders",
                type: "varchar(255)",
                maxLength: 255,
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
                name: "IX_Folders_CloudFolderId",
                table: "Folders",
                column: "CloudFolderId");

            migrationBuilder.CreateIndex(
                name: "IX_Tenants_StorageProviderId",
                table: "Tenants",
                column: "StorageProviderId");

            migrationBuilder.AddForeignKey(
                name: "FK_Tenants_StorageProviders_StorageProviderId",
                table: "Tenants",
                column: "StorageProviderId",
                principalTable: "StorageProviders",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }
    }
}
