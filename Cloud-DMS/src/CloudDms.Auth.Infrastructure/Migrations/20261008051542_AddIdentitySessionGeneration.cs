using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CloudDms.Auth.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddIdentitySessionGeneration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "SessionGeneration",
                table: "Sessions",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<long>(
                name: "SessionGeneration",
                table: "Identities",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            // Family trước nâng cấp giữ generation=0; mọi identity hiện có chuyển sang 1.
            // Rollout buộc đăng nhập lại, không khôi phục family từng bị disable trước bản sửa.
            migrationBuilder.Sql("UPDATE `Identities` SET `SessionGeneration` = 1");

            // Chỉ snapshot legacy cùng entity/version và đủ proof mới nhận generation bền vững.
            // Hash là hash request provisioning, không phải hash payload snapshot; giữ nguyên hash/result/ACK.
            migrationBuilder.Sql("""
                UPDATE `OutboxMessages` o
                JOIN `Identities` i ON i.`UserId`=o.`UserId` AND i.`Version`=o.`Version`
                SET o.`Payload`=CASE WHEN JSON_VALID(o.`Payload`) THEN
                  CASE WHEN JSON_TYPE(o.`Payload`)='OBJECT'
                    AND JSON_CONTAINS_PATH(o.`Payload`,'one','$.sessionGeneration')=0
                    AND JSON_TYPE(JSON_EXTRACT(o.`Payload`,'$.schemaVersion'))='INTEGER'
                    AND JSON_EXTRACT(o.`Payload`,'$.schemaVersion')=1
                    AND JSON_TYPE(JSON_EXTRACT(o.`Payload`,'$.userId'))='STRING'
                    AND JSON_UNQUOTE(JSON_EXTRACT(o.`Payload`,'$.userId'))=LOWER(REPLACE(i.`UserId`,'-',''))
                    AND JSON_TYPE(JSON_EXTRACT(o.`Payload`,'$.identityVersion'))='INTEGER'
                    AND JSON_EXTRACT(o.`Payload`,'$.identityVersion')=i.`Version`
                    AND JSON_TYPE(JSON_EXTRACT(o.`Payload`,'$.active'))='BOOLEAN'
                    AND JSON_UNQUOTE(JSON_EXTRACT(o.`Payload`,'$.active'))=IF(i.`IsActive`,'true','false')
                    AND JSON_TYPE(JSON_EXTRACT(o.`Payload`,'$.ready'))='BOOLEAN'
                    AND JSON_UNQUOTE(JSON_EXTRACT(o.`Payload`,'$.ready'))=IF(i.`Ready`,'true','false')
                    AND JSON_TYPE(JSON_EXTRACT(o.`Payload`,'$.complete'))='BOOLEAN'
                    AND JSON_UNQUOTE(JSON_EXTRACT(o.`Payload`,'$.complete'))='true'
                  THEN JSON_SET(o.`Payload`,'$.sessionGeneration',i.`SessionGeneration`,
                    '$.sessionGenerationSchema','legacy-auth-v1-migrated')
                  ELSE o.`Payload` END
                ELSE o.`Payload` END
                WHERE o.`Kind`='IdentityProvisioned'
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            throw new System.NotSupportedException("Session revocation generation migration is forward-only.");
        }
    }
}
