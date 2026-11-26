using CleanArchCqrs.Infrastructure.Persistence;
using FluentAssertions;

namespace CleanArchCqrs.Tests.Migrations;

/// <summary>
/// Đảm bảo migration seed admin cục bộ đã bị xoá khỏi assembly.
/// </summary>
public class ForbiddenMigrationTests
{
    [Fact]
    public void SeedLocalSystemAdminMigration_IsNotShipped() =>
        typeof(AppDbContext).Assembly.GetTypes().Should().NotContain(t => t.Name == "SeedLocalSystemAdmin");
}
