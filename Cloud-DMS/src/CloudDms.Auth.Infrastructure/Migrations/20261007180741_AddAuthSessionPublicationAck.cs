using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace CloudDms.Auth.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddAuthSessionPublicationAck : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ProjectionAppliedAt",
                table: "OutboxMessages",
                type: "datetime(6)",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            throw new NotSupportedException("Auth session publication migration requires a forward-only recovery plan.");
        }
    }
}
