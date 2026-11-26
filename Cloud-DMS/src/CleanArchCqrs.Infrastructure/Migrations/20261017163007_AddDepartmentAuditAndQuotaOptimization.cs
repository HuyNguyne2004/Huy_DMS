using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CleanArchCqrs.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddDepartmentAuditAndQuotaOptimization : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "DepartmentId",
                table: "UserStorageQuotas",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci",
                oldClrType: typeof(Guid),
                oldType: "char(36)")
                .OldAnnotation("Relational:Collation", "ascii_general_ci");

            migrationBuilder.AddColumn<Guid>(
                name: "DepartmentId",
                table: "AuditLogs",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.CreateIndex(
                name: "IX_AuditLogs_DepartmentId",
                table: "AuditLogs",
                column: "DepartmentId");

            migrationBuilder.CreateIndex(
                name: "IX_AuditLogs_TenantId_DepartmentId_CreatedAt",
                table: "AuditLogs",
                columns: new[] { "TenantId", "DepartmentId", "CreatedAt" });

            migrationBuilder.AddForeignKey(
                name: "FK_AuditLogs_Departments_DepartmentId",
                table: "AuditLogs",
                column: "DepartmentId",
                principalTable: "Departments",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql(@"
                UPDATE `UserStorageQuotas` q
                INNER JOIN `Users` u ON q.`UserId` = u.`Id`
                SET q.`DepartmentId` = u.`DepartmentId`
                WHERE q.`DepartmentId` IS NULL AND u.`DepartmentId` IS NOT NULL;
            ");

            migrationBuilder.Sql(@"
                UPDATE `AuditLogs` a
                INNER JOIN `Users` u ON a.`UserId` = u.`Id`
                SET a.`DepartmentId` = u.`DepartmentId`
                WHERE a.`DepartmentId` IS NULL AND u.`DepartmentId` IS NOT NULL;
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_AuditLogs_Departments_DepartmentId",
                table: "AuditLogs");

            migrationBuilder.DropIndex(
                name: "IX_AuditLogs_DepartmentId",
                table: "AuditLogs");

            migrationBuilder.DropIndex(
                name: "IX_AuditLogs_TenantId_DepartmentId_CreatedAt",
                table: "AuditLogs");

            migrationBuilder.DropColumn(
                name: "DepartmentId",
                table: "AuditLogs");

            migrationBuilder.AlterColumn<Guid>(
                name: "DepartmentId",
                table: "UserStorageQuotas",
                type: "char(36)",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                collation: "ascii_general_ci",
                oldClrType: typeof(Guid),
                oldType: "char(36)",
                oldNullable: true)
                .OldAnnotation("Relational:Collation", "ascii_general_ci");
        }
    }
}
