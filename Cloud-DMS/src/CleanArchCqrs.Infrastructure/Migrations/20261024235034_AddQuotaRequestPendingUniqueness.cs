using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CleanArchCqrs.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddQuotaRequestPendingUniqueness : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "PendingUniquenessKey",
                table: "QuotaRequests",
                type: "varchar(100)",
                maxLength: 100,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            // Final review I-2: backfill khoá cho request Pending đã có. Nếu dữ liệu cũ lỡ có >1 Pending cùng
            // requester+loại (race trước khi có index), chỉ gán khoá cho 1 dòng (Id nhỏ nhất) để tạo được
            // UNIQUE INDEX; các dòng còn lại vẫn Pending, xử lý bình thường, chỉ không giữ khoá.
            migrationBuilder.Sql(@"
UPDATE `QuotaRequests` q
JOIN (SELECT MIN(`Id`) AS `KeepId`
      FROM `QuotaRequests`
      WHERE `Status` = 'Pending'
      GROUP BY `RequesterId`, `QuotaType`) k ON k.`KeepId` = q.`Id`
SET q.`PendingUniquenessKey` = CONCAT(q.`RequesterId`, '|', q.`QuotaType`);");

            migrationBuilder.CreateIndex(
                name: "IX_QuotaRequests_PendingUniquenessKey",
                table: "QuotaRequests",
                column: "PendingUniquenessKey",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_QuotaRequests_PendingUniquenessKey",
                table: "QuotaRequests");

            migrationBuilder.DropColumn(
                name: "PendingUniquenessKey",
                table: "QuotaRequests");
        }
    }
}
