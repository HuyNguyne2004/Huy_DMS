using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
namespace CloudDms.Auth.Infrastructure.Persistence;
public sealed class DesignTimeAuthDbContextFactory : IDesignTimeDbContextFactory<AuthDbContext>
{
    public AuthDbContext CreateDbContext(string[] args) => new(new DbContextOptionsBuilder<AuthDbContext>()
     .UseMySql("Server=127.0.0.1;Database=cloud_dms_auth_design_only;User ID=design_only", new MySqlServerVersion(new Version(8, 0, 36))).Options);
}
