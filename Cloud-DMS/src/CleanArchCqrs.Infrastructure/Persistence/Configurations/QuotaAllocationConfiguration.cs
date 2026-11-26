using CleanArchCqrs.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CleanArchCqrs.Infrastructure.Persistence.Configurations;

public class QuotaAllocationConfiguration : IEntityTypeConfiguration<QuotaAllocation>
{
    public void Configure(EntityTypeBuilder<QuotaAllocation> builder)
    {
        builder.ToTable("QuotaAllocations");

        builder.HasKey(q => q.Id);

        // Version là concurrency token, service phân bổ tự tăng thủ công.
        builder.Property(q => q.Version)
            .IsConcurrencyToken();

        builder.Property(q => q.GrantedBytes).IsRequired();
        builder.Property(q => q.AllocatedToChildrenBytes).IsRequired();
        builder.Property(q => q.UsedBytes).IsRequired();

        // FK tới StorageProviders (Restrict vì không xóa provider khi còn phân bổ).
        builder.HasOne(q => q.StorageProvider)
            .WithMany()
            .HasForeignKey(q => q.StorageProviderId)
            .OnDelete(DeleteBehavior.Restrict);

        // Tự tham chiếu tới phân bổ cha (Restrict).
        builder.HasOne(q => q.ParentAllocation)
            .WithMany()
            .HasForeignKey(q => q.ParentAllocationId)
            .OnDelete(DeleteBehavior.Restrict);

        // Unique index: mỗi chủ sở hữu chỉ có một phân bổ trên mỗi tài khoản lưu trữ.
        builder.HasIndex(q => new { q.OwnerKind, q.OwnerId, q.StorageProviderId })
            .IsUnique();

        builder.HasIndex(q => q.TenantId);
        builder.HasIndex(q => q.StorageProviderId);
        builder.HasIndex(q => q.ParentAllocationId);
        builder.HasIndex(q => q.RootAllocationId);
    }
}
