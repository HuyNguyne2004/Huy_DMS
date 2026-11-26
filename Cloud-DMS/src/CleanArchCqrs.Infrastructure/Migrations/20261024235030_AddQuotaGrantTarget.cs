using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CleanArchCqrs.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddQuotaGrantTarget : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "TargetEntityId",
                table: "QuotaGrants",
                type: "char(36)",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                collation: "ascii_general_ci");

            migrationBuilder.AddColumn<string>(
                name: "TargetKind",
                table: "QuotaGrants",
                type: "varchar(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "")
                .Annotation("MySql:CharSet", "utf8mb4");

            // Final review I-1: backfill grant tạo trước migration theo đúng quy tắc chọn field cũ của
            // DecideQuotaRequestCommandHandler (SystemAdmin > TenantAdmin > DepartmentAdmin > Employee) tại thời
            // điểm migrate — best effort cho dữ liệu cũ; grant mới luôn được Decide ghi trực tiếp. SystemAdmin
            // để trống TargetKind (Decide không bao giờ tăng quota SystemAdmin → worker bỏ qua, không trừ).
            migrationBuilder.Sql(@"
UPDATE `QuotaGrants` g
JOIN `Users` u ON u.`Id` = g.`AccountId`
SET g.`TargetKind` = CASE
        WHEN EXISTS (SELECT 1 FROM `UserRoles` ur JOIN `Roles` r ON r.`Id` = ur.`RoleId`
                     WHERE ur.`UserId` = u.`Id` AND r.`Name` = 'SystemAdmin') THEN ''
        WHEN EXISTS (SELECT 1 FROM `UserRoles` ur JOIN `Roles` r ON r.`Id` = ur.`RoleId`
                     WHERE ur.`UserId` = u.`Id` AND r.`Name` = 'TenantAdmin') AND u.`TenantId` IS NOT NULL THEN 'Tenant'
        WHEN EXISTS (SELECT 1 FROM `UserRoles` ur JOIN `Roles` r ON r.`Id` = ur.`RoleId`
                     WHERE ur.`UserId` = u.`Id` AND r.`Name` = 'DepartmentAdmin') AND u.`DepartmentId` IS NOT NULL THEN 'Department'
        ELSE 'User' END,
    g.`TargetEntityId` = CASE
        WHEN EXISTS (SELECT 1 FROM `UserRoles` ur JOIN `Roles` r ON r.`Id` = ur.`RoleId`
                     WHERE ur.`UserId` = u.`Id` AND r.`Name` = 'SystemAdmin') THEN g.`TargetEntityId`
        WHEN EXISTS (SELECT 1 FROM `UserRoles` ur JOIN `Roles` r ON r.`Id` = ur.`RoleId`
                     WHERE ur.`UserId` = u.`Id` AND r.`Name` = 'TenantAdmin') AND u.`TenantId` IS NOT NULL THEN u.`TenantId`
        WHEN EXISTS (SELECT 1 FROM `UserRoles` ur JOIN `Roles` r ON r.`Id` = ur.`RoleId`
                     WHERE ur.`UserId` = u.`Id` AND r.`Name` = 'DepartmentAdmin') AND u.`DepartmentId` IS NOT NULL THEN u.`DepartmentId`
        ELSE u.`Id` END
WHERE g.`TargetKind` = '';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "TargetEntityId",
                table: "QuotaGrants");

            migrationBuilder.DropColumn(
                name: "TargetKind",
                table: "QuotaGrants");
        }
    }
}
