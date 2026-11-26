using CleanArchCqrs.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CleanArchCqrs.Infrastructure.Persistence.Configurations;

public class FileMetadataConfiguration : IEntityTypeConfiguration<FileMetadata>
{
    public void Configure(EntityTypeBuilder<FileMetadata> builder)
    {
        builder.ToTable("FileMetadata");

        builder.HasKey(m => m.Id);

        builder.Property(m => m.Author)
            .IsRequired()
            .HasMaxLength(255);

        builder.Property(m => m.Title)
            .IsRequired()
            .HasMaxLength(255);

        builder.Property(m => m.OtherTitle)
            .HasMaxLength(255);

        builder.Property(m => m.IssueYear)
            .IsRequired();

        builder.Property(m => m.Keywords)
            .HasMaxLength(500);

        builder.Property(m => m.Abstract)
            .HasMaxLength(4000);

        builder.Property(m => m.Description)
            .HasMaxLength(2000);

        // Quan hệ 1-1 với FileEntry
        builder.HasOne(m => m.FileEntry)
            .WithOne(f => f.Metadata)
            .HasForeignKey<FileMetadata>(m => m.FileEntryId)
            .OnDelete(DeleteBehavior.Cascade);

        // Chỉ mục tối ưu hóa tìm kiếm
        builder.HasIndex(m => m.FileEntryId)
            .IsUnique();

        builder.HasIndex(m => m.Title);
        builder.HasIndex(m => m.Author);
    }
}

