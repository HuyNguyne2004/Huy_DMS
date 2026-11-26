using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CleanArchCqrs.Infrastructure.Persistence.Configurations;

/// <summary>
/// Cấu hình EF cho bảng append-only QuotaHistory (BR-11).
/// KHÔNG thêm mapping/hành vi hỗ trợ Update/Delete — entity chỉ được Add.
/// </summary>
public class QuotaHistoryConfiguration : IEntityTypeConfiguration<QuotaHistory>
{
    public void Configure(EntityTypeBuilder<QuotaHistory> builder)
    {
        builder.ToTable("QuotaHistories");

        builder.HasKey(h => h.Id);

        builder.Property(h => h.EventType)
            .HasConversion<string>()
            .HasMaxLength(32)
            .IsRequired();

        builder.Property(h => h.OldQuotaBytes)
            .IsRequired();

        builder.Property(h => h.NewQuotaBytes)
            .IsRequired();

        builder.Property(h => h.Note)
            .HasMaxLength(1000);

        builder.Property(h => h.OccurredAt)
            .IsRequired();

        builder.HasOne(h => h.Account)
            .WithMany()
            .HasForeignKey(h => h.AccountId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(h => h.QuotaRequest)
            .WithMany()
            .HasForeignKey(h => h.QuotaRequestId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(h => h.AccountId);
        builder.HasIndex(h => h.QuotaRequestId);
    }
}
