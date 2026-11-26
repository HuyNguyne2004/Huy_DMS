using CleanArchCqrs.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CleanArchCqrs.Infrastructure.Persistence.Configurations;

public sealed class ArchiveMemberConfiguration : IEntityTypeConfiguration<ArchiveMember>
{
    public void Configure(EntityTypeBuilder<ArchiveMember> b)
    {
        b.ToTable("ArchiveMembers");
        b.HasKey(m => m.Id);
        b.Property(m => m.Path).HasMaxLength(512).UseCollation("utf8mb4_bin").IsRequired();
        b.Property(m => m.ParentPath).HasMaxLength(512).UseCollation("utf8mb4_bin").IsRequired();
        b.Property(m => m.Name).HasMaxLength(512).IsRequired();
        b.HasIndex(m => new { m.TenantId, m.PackageFileId, m.DocumentVersion, m.Path }).IsUnique();
        b.HasOne<FileEntry>().WithMany().HasForeignKey(m => new { m.TenantId, m.PackageFileId })
            .HasPrincipalKey(f => new { f.TenantId, f.Id }).OnDelete(DeleteBehavior.Cascade);
    }
}
