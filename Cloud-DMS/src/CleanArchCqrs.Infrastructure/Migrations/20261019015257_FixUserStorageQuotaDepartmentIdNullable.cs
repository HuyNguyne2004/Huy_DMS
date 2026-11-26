using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CleanArchCqrs.Infrastructure.Migrations
{
    // Khôi phục UserStorageQuotas.DepartmentId về nullable: migration
    // 20261008080707_AddAuthorizationStateAndDepartmentQuota đã ALTER COLUMN cột này thành NOT NULL,
    // nhưng model (UserStorageQuotaConfiguration.cs: IsRequired(false)) và luồng "Admin-First /
    // Self-Setup" của CreateDepartmentAdminCommandHandler (tạo UserStorageQuota trước khi có phòng ban,
    // DepartmentId = null) luôn cần cột này nullable. Drift này khiến Self-Setup ném
    // DbUpdateException ("Column 'DepartmentId' cannot be null") khi chạy với MySQL thật — xác nhận
    // bằng tests/CloudDms.IntegrationTests/Persistence/UserStorageQuotaSelfSetupSchemaTests.cs.
    // Không có dữ liệu hiện hữu nào bị mất: ALTER COLUMN chỉ nới ràng buộc, không đổi giá trị.
    /// <inheritdoc />
    public partial class FixUserStorageQuotaDepartmentIdNullable : Migration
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
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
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
