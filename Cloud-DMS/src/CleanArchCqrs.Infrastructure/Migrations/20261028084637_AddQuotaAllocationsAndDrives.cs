using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CleanArchCqrs.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddQuotaAllocationsAndDrives : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Migration này được sinh từ snapshot lệch với chuỗi migration thật:
            // - Unique index (TenantId, ParentFolderId, Name) chỉ có trong snapshot, chưa Up() nào tạo
            //   → chỉ drop khi DB thực sự có (DB tạo bằng EnsureCreated).
            // - Folders.Name trên DB dựng bằng migration là longtext → đổi về varchar(255) như model
            //   để tạo được index (TenantId, ParentFolderId, Name) bên dưới.
            // - Folders.CloudFolderId/OwnerId (+ index, FK) đã do 20261021131756 thêm;
            //   Departments.InterimHandoverFolderId/VacantLeadQuotaBytes đã do 20261024082448 thêm;
            //   AuditLogs.DepartmentId (+ index, FK) đã do 20261017163007 thêm → không thêm lại.
            migrationBuilder.Sql(
                """
                SET @drop_folder_name_ix := (
                    SELECT IF(COUNT(*) > 0,
                        'ALTER TABLE `Folders` DROP INDEX `IX_Folders_TenantId_ParentFolderId_Name`',
                        'SELECT 1')
                    FROM information_schema.statistics
                    WHERE table_schema = DATABASE()
                      AND table_name = 'Folders'
                      AND index_name = 'IX_Folders_TenantId_ParentFolderId_Name');
                PREPARE drop_folder_name_ix_stmt FROM @drop_folder_name_ix;
                EXECUTE drop_folder_name_ix_stmt;
                DEALLOCATE PREPARE drop_folder_name_ix_stmt;
                """);

            migrationBuilder.AlterColumn<string>(
                name: "Name",
                table: "Folders",
                type: "varchar(255)",
                maxLength: 255,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "longtext")
                .Annotation("MySql:CharSet", "utf8mb4")
                .OldAnnotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.AddColumn<Guid>(
                name: "QuotaAllocationId",
                table: "LegacyUploadIntents",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.AddColumn<DateTime>(
                name: "DeletedAt",
                table: "Folders",
                type: "datetime(6)",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "DeletedByUserId",
                table: "Folders",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.AddColumn<int>(
                name: "DriveKind",
                table: "Folders",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "DriveOwnerId",
                table: "Folders",
                type: "char(36)",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                collation: "ascii_general_ci");

            migrationBuilder.AddColumn<bool>(
                name: "IsDeleted",
                table: "Folders",
                type: "tinyint(1)",
                nullable: false,
                defaultValue: false);


            migrationBuilder.AddColumn<Guid>(
                name: "TrashedWithFolderId",
                table: "Folders",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.AddColumn<Guid>(
                name: "QuotaAllocationId",
                table: "FileUploadSessions",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.AddColumn<int>(
                name: "DriveKind",
                table: "FileEntries",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid>(
                name: "DriveOwnerId",
                table: "FileEntries",
                type: "char(36)",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                collation: "ascii_general_ci");

            migrationBuilder.AddColumn<Guid>(
                name: "QuotaAllocationId",
                table: "FileEntries",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");

            migrationBuilder.AddColumn<Guid>(
                name: "TrashedWithFolderId",
                table: "FileEntries",
                type: "char(36)",
                nullable: true,
                collation: "ascii_general_ci");


            migrationBuilder.AddColumn<long>(
                name: "SharedQuotaBytes",
                table: "Departments",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "SharedUsedBytes",
                table: "Departments",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);


            migrationBuilder.CreateTable(
                name: "ExternalFolders",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    TenantId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    StorageProviderId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    NodeKind = table.Column<int>(type: "int", nullable: false),
                    NodeId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    ExternalFolderId = table.Column<string>(type: "varchar(512)", maxLength: 512, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExternalFolders", x => x.Id);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateTable(
                name: "QuotaAllocations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    TenantId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    OwnerKind = table.Column<int>(type: "int", nullable: false),
                    OwnerId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    StorageProviderId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    ParentAllocationId = table.Column<Guid>(type: "char(36)", nullable: true, collation: "ascii_general_ci"),
                    RootAllocationId = table.Column<Guid>(type: "char(36)", nullable: false, collation: "ascii_general_ci"),
                    GrantedBytes = table.Column<long>(type: "bigint", nullable: false),
                    AllocatedToChildrenBytes = table.Column<long>(type: "bigint", nullable: false),
                    UsedBytes = table.Column<long>(type: "bigint", nullable: false),
                    Version = table.Column<long>(type: "bigint", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "datetime(6)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QuotaAllocations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_QuotaAllocations_QuotaAllocations_ParentAllocationId",
                        column: x => x.ParentAllocationId,
                        principalTable: "QuotaAllocations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_QuotaAllocations_StorageProviders_StorageProviderId",
                        column: x => x.StorageProviderId,
                        principalTable: "StorageProviders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                })
                .Annotation("MySql:CharSet", "utf8mb4");


            migrationBuilder.CreateIndex(
                name: "IX_Folders_DriveKind_DriveOwnerId_ParentFolderId",
                table: "Folders",
                columns: new[] { "DriveKind", "DriveOwnerId", "ParentFolderId" });


            migrationBuilder.CreateIndex(
                name: "IX_Folders_TenantId_ParentFolderId_Name",
                table: "Folders",
                columns: new[] { "TenantId", "ParentFolderId", "Name" });

            migrationBuilder.CreateIndex(
                name: "IX_FileEntries_DriveKind_DriveOwnerId_FolderId",
                table: "FileEntries",
                columns: new[] { "DriveKind", "DriveOwnerId", "FolderId" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Departments_SharedQuotaBytes_NonNegative",
                table: "Departments",
                sql: "`SharedQuotaBytes` >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Departments_SharedUsedBytes_NonNegative",
                table: "Departments",
                sql: "`SharedUsedBytes` >= 0");


            migrationBuilder.CreateIndex(
                name: "IX_ExternalFolders_StorageProviderId",
                table: "ExternalFolders",
                column: "StorageProviderId");

            migrationBuilder.CreateIndex(
                name: "IX_ExternalFolders_StorageProviderId_NodeKind_NodeId",
                table: "ExternalFolders",
                columns: new[] { "StorageProviderId", "NodeKind", "NodeId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ExternalFolders_TenantId",
                table: "ExternalFolders",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_QuotaAllocations_OwnerKind_OwnerId_StorageProviderId",
                table: "QuotaAllocations",
                columns: new[] { "OwnerKind", "OwnerId", "StorageProviderId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_QuotaAllocations_ParentAllocationId",
                table: "QuotaAllocations",
                column: "ParentAllocationId");

            migrationBuilder.CreateIndex(
                name: "IX_QuotaAllocations_RootAllocationId",
                table: "QuotaAllocations",
                column: "RootAllocationId");

            migrationBuilder.CreateIndex(
                name: "IX_QuotaAllocations_StorageProviderId",
                table: "QuotaAllocations",
                column: "StorageProviderId");

            migrationBuilder.CreateIndex(
                name: "IX_QuotaAllocations_TenantId",
                table: "QuotaAllocations",
                column: "TenantId");

        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

            migrationBuilder.DropTable(
                name: "ExternalFolders");

            migrationBuilder.DropTable(
                name: "QuotaAllocations");


            migrationBuilder.DropIndex(
                name: "IX_Folders_DriveKind_DriveOwnerId_ParentFolderId",
                table: "Folders");


            migrationBuilder.DropIndex(
                name: "IX_Folders_TenantId_ParentFolderId_Name",
                table: "Folders");

            migrationBuilder.DropIndex(
                name: "IX_FileEntries_DriveKind_DriveOwnerId_FolderId",
                table: "FileEntries");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Departments_SharedQuotaBytes_NonNegative",
                table: "Departments");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Departments_SharedUsedBytes_NonNegative",
                table: "Departments");


            migrationBuilder.DropColumn(
                name: "QuotaAllocationId",
                table: "LegacyUploadIntents");


            migrationBuilder.DropColumn(
                name: "DeletedAt",
                table: "Folders");

            migrationBuilder.DropColumn(
                name: "DeletedByUserId",
                table: "Folders");

            migrationBuilder.DropColumn(
                name: "DriveKind",
                table: "Folders");

            migrationBuilder.DropColumn(
                name: "DriveOwnerId",
                table: "Folders");

            migrationBuilder.DropColumn(
                name: "IsDeleted",
                table: "Folders");


            migrationBuilder.DropColumn(
                name: "TrashedWithFolderId",
                table: "Folders");

            migrationBuilder.DropColumn(
                name: "QuotaAllocationId",
                table: "FileUploadSessions");

            migrationBuilder.DropColumn(
                name: "DriveKind",
                table: "FileEntries");

            migrationBuilder.DropColumn(
                name: "DriveOwnerId",
                table: "FileEntries");

            migrationBuilder.DropColumn(
                name: "QuotaAllocationId",
                table: "FileEntries");

            migrationBuilder.DropColumn(
                name: "TrashedWithFolderId",
                table: "FileEntries");


            migrationBuilder.DropColumn(
                name: "SharedQuotaBytes",
                table: "Departments");

            migrationBuilder.DropColumn(
                name: "SharedUsedBytes",
                table: "Departments");

            migrationBuilder.AlterColumn<string>(
                name: "Name",
                table: "Folders",
                type: "longtext",
                nullable: false,
                oldClrType: typeof(string),
                oldType: "varchar(255)",
                oldMaxLength: 255)
                .Annotation("MySql:CharSet", "utf8mb4")
                .OldAnnotation("MySql:CharSet", "utf8mb4");
        }
    }
}
