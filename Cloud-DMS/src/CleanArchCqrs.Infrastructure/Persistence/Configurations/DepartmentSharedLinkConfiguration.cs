using CleanArchCqrs.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CleanArchCqrs.Infrastructure.Persistence.Configurations;

public class DepartmentSharedLinkConfiguration : IEntityTypeConfiguration<DepartmentSharedLink>
{
    public void Configure(EntityTypeBuilder<DepartmentSharedLink> builder)
    {
        builder.ToTable("DepartmentSharedLinks");

        builder.HasKey(d => d.Id);

        builder.HasOne(d => d.FileEntry)
            .WithMany()
            .HasForeignKey(d => d.FileEntryId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(d => d.FileEntryId)
            .IsUnique();

        builder.HasIndex(d => new { d.DepartmentId, d.TargetFolderId });
    }
}
