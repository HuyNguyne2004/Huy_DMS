using CleanArchCqrs.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CleanArchCqrs.Infrastructure.Persistence.Configurations;

public class QuotaLockNoticeConfiguration : IEntityTypeConfiguration<QuotaLockNotice>
{
    public void Configure(EntityTypeBuilder<QuotaLockNotice> builder)
    {
        builder.ToTable("QuotaLockNotices");

        builder.HasKey(q => q.Id);

        builder.Property(q => q.SubjectKind)
            .HasConversion<string>()
            .HasMaxLength(32)
            .IsRequired();

        builder.Property(q => q.Reason)
            .HasConversion<string>()
            .HasMaxLength(32)
            .IsRequired();

        builder.Property(q => q.SubjectId).IsRequired();

        // Unique index (SubjectKind, SubjectId, Reason) — mỗi lý do khoá chỉ lưu một lần mỗi đối tượng.
        builder.HasIndex(q => new { q.SubjectKind, q.SubjectId, q.Reason })
            .IsUnique();

        builder.HasIndex(q => q.TenantId);
    }
}
