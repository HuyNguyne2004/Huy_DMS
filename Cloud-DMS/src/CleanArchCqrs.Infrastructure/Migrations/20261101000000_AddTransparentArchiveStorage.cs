using CleanArchCqrs.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CleanArchCqrs.Infrastructure.Migrations;

[DbContext(typeof(AppDbContext))]
[Migration("20261101000000_AddTransparentArchiveStorage")]
public class AddTransparentArchiveStorage : Migration
{
    protected override void Up(MigrationBuilder b)
    {
        b.AddColumn<string>("ArchiveKind", "FileEntries", type: "longtext", nullable: true);
        b.AddColumn<long>("OriginalSizeBytes", "FileEntries", type: "bigint", nullable: true);
    }
    protected override void Down(MigrationBuilder b)
    {
        b.DropColumn("ArchiveKind", "FileEntries");
        b.DropColumn("OriginalSizeBytes", "FileEntries");
    }
}
