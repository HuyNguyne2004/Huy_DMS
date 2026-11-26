using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CleanArchCqrs.Infrastructure.Persistence.Configurations;

public class QuotaRequestConfiguration : IEntityTypeConfiguration<QuotaRequest>
{
    public void Configure(EntityTypeBuilder<QuotaRequest> builder)
    {
        builder.ToTable("QuotaRequests");

        builder.HasKey(q => q.Id);

        builder.Property(q => q.QuotaType)
            .IsRequired()
            .HasMaxLength(50);

        builder.Property(q => q.CurrentQuotaBytes)
            .IsRequired();

        builder.Property(q => q.RequestedAdditionalBytes)
            .IsRequired();

        builder.Property(q => q.Reason)
            .IsRequired()
            .HasMaxLength(1000);

        builder.Property(q => q.Status)
            .HasConversion<string>()
            .HasMaxLength(32)
            .HasDefaultValue(QuotaRequestStatus.Pending)
            .IsRequired();

        builder.Property(q => q.RejectionReason)
            .HasMaxLength(1000);

        builder.Property(q => q.RowVersion)
            .IsRowVersion();

        builder.HasOne(q => q.Requester)
            .WithMany()
            .HasForeignKey(q => q.RequesterId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(q => q.Approver)
            .WithMany()
            .HasForeignKey(q => q.ApproverId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(q => q.DecidedByUser)
            .WithMany()
            .HasForeignKey(q => q.DecidedByUserId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(q => q.RequesterId);
        builder.HasIndex(q => q.ApproverId);
        builder.HasIndex(q => q.Status);

        // Final review I-2: chặn race BR-01 ở mức DB (nhiều NULL không vi phạm UNIQUE trong MySQL).
        builder.Property(q => q.PendingUniquenessKey)
            .HasMaxLength(100);
        builder.HasIndex(q => q.PendingUniquenessKey)
            .IsUnique();
    }
}
