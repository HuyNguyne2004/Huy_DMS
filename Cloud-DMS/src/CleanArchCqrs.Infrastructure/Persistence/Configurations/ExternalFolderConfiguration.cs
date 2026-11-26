using CleanArchCqrs.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CleanArchCqrs.Infrastructure.Persistence.Configurations;

public class ExternalFolderConfiguration : IEntityTypeConfiguration<ExternalFolder>
{
    public void Configure(EntityTypeBuilder<ExternalFolder> builder)
    {
        builder.ToTable("ExternalFolders");

        builder.HasKey(e => e.Id);

        builder.Property(e => e.ExternalFolderId)
            .IsRequired()
            .HasMaxLength(512);

        // Unique: mỗi (provider, loại nút, id nút) chỉ ánh xạ đến một thư mục ngoài.
        builder.HasIndex(e => new { e.StorageProviderId, e.NodeKind, e.NodeId })
            .IsUnique();

        builder.HasIndex(e => e.TenantId);
        builder.HasIndex(e => e.StorageProviderId);
    }
}
