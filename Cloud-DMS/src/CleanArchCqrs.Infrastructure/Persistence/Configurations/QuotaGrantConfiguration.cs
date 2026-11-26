using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CleanArchCqrs.Infrastructure.Persistence.Configurations;

public class QuotaGrantConfiguration : IEntityTypeConfiguration<QuotaGrant>
{
    public void Configure(EntityTypeBuilder<QuotaGrant> builder)
    {
        builder.ToTable("QuotaGrants");

        builder.HasKey(g => g.Id);

        builder.Property(g => g.GrantedBytes)
            .IsRequired();

        builder.Property(g => g.ExpiresAt)
            .IsRequired();

        builder.Property(g => g.TargetKind)
            .HasMaxLength(32)
            .IsRequired();

        builder.Property(g => g.TargetEntityId)
            .IsRequired();

        builder.Property(g => g.Status)
            .HasConversion<string>()
            .HasMaxLength(32)
            .HasDefaultValue(QuotaGrantStatus.Active)
            .IsRequired();

        builder.HasOne(g => g.QuotaRequest)
            .WithMany()
            .HasForeignKey(g => g.QuotaRequestId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(g => g.Account)
            .WithMany()
            .HasForeignKey(g => g.AccountId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(g => g.QuotaRequestId);
        builder.HasIndex(g => g.AccountId);
        builder.HasIndex(g => g.Status);
    }
}
