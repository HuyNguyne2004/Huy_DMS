using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CloudDms.Auth.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddUniqueGoogleIdentityLink : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_ExternalIdentities_Issuer_UserId",
                table: "ExternalIdentities",
                columns: new[] { "Issuer", "UserId" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_ExternalIdentities_Issuer_UserId",
                table: "ExternalIdentities");
        }
    }
}
