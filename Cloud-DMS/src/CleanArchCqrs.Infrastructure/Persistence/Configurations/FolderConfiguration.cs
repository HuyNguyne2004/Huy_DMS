using CleanArchCqrs.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CleanArchCqrs.Infrastructure.Persistence.Configurations;

public class FolderConfiguration : IEntityTypeConfiguration<Folder>
{
    public void Configure(EntityTypeBuilder<Folder> builder)
    {
        builder.ToTable("Folders");

        builder.HasKey(f => f.Id);
        builder.Property(f => f.AuthorizationVersion).HasDefaultValue(1L).IsConcurrencyToken();

        builder.Property(f => f.Name)
            .IsRequired()
            .HasMaxLength(255);

        builder.HasOne(f => f.Tenant)
            .WithMany()
            .HasForeignKey(f => f.TenantId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(f => f.ParentFolder)
            .WithMany(f => f.Children)
            .HasForeignKey(f => f.ParentFolderId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(f => f.Department)
            .WithMany(d => d.Folders)
            .HasForeignKey(f => f.DepartmentId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(f => f.Owner)
            .WithMany()
            .HasForeignKey(f => f.OwnerId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(f => f.TenantId);
        builder.HasIndex(f => f.DepartmentId);
        builder.HasIndex(f => f.OwnerId);
        builder.HasIndex(f => f.ParentFolderId);

        // Bỏ unique index cũ (TenantId, ParentFolderId, Name) vì multi-provider cho phép trùng tên.
        builder.HasIndex(f => new { f.TenantId, f.ParentFolderId, f.Name })
            .IsUnique(false);

        builder.Property(f => f.IsPendingHandover)
            .IsRequired()
            .HasDefaultValue(false);

        // Index tra cứu theo drive.
        builder.HasIndex(f => new { f.DriveKind, f.DriveOwnerId, f.ParentFolderId });
    }
}
