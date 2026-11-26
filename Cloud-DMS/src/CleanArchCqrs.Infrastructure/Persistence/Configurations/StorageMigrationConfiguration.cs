using CleanArchCqrs.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CleanArchCqrs.Infrastructure.Persistence.Configurations;

public class StorageMigrationProviderLockConfiguration : IEntityTypeConfiguration<StorageMigrationProviderLock>
{
    public void Configure(EntityTypeBuilder<StorageMigrationProviderLock> b)
    {
        b.HasKey(x => x.ProviderId);
        b.HasOne<StorageProvider>().WithMany().HasForeignKey(x => x.ProviderId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<StorageMigrationJob>().WithMany().HasForeignKey(x => x.JobId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.JobId);
    }
}

public class StorageMigrationJobConfiguration : IEntityTypeConfiguration<StorageMigrationJob>
{
    public void Configure(EntityTypeBuilder<StorageMigrationJob> b)
    {
        b.HasIndex(x => x.RequestKey).IsUnique(); b.Property(x => x.RequestKey).HasMaxLength(128);
        b.Property(x => x.Revision).IsConcurrencyToken();
        b.HasIndex(x => new { x.Participating, x.Maintenance });
    }
}
public class StorageMigrationTenantConfiguration : IEntityTypeConfiguration<StorageMigrationTenant>
{
    public void Configure(EntityTypeBuilder<StorageMigrationTenant> b) => b.HasIndex(x => new { x.JobId, x.TenantId }).IsUnique();
}
public class StorageMigrationItemConfiguration : IEntityTypeConfiguration<StorageMigrationItem>
{
    public void Configure(EntityTypeBuilder<StorageMigrationItem> b)
    {
        b.Property(x => x.SourceKey).HasMaxLength(256);
        b.HasIndex(x => new { x.JobId, x.TenantId, x.SourceKey }).IsUnique();
        b.HasIndex(x => new { x.JobId, x.State });
    }
}
