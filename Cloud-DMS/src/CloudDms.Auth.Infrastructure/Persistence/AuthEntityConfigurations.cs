using CloudDms.Auth.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace CloudDms.Auth.Infrastructure.Persistence;

public static class AuthEntityConfigurations
{
    public static void Configure(ModelBuilder model, bool isMySql)
    {
        var guard = model.Entity<AuthSecurityGuard>();
        guard.HasKey(x => x.Id);
        guard.Property(x => x.LeaseId).HasMaxLength(32);
        guard.Property(x => x.LeaseOwner).HasMaxLength(64);
        guard.Property(x => x.LeaseGeneration).HasMaxLength(64);
        guard.Property(x => x.LeaseRunId).HasMaxLength(64);
        guard.HasData(new AuthSecurityGuard { Id = 1 });
        var identity = model.Entity<AuthIdentity>();
        identity.HasKey(x => x.UserId);
        identity.Property(x => x.NormalizedEmail).HasMaxLength(320);
        identity.HasIndex(x => x.NormalizedEmail).IsUnique();
        identity.Property(x => x.PasswordHash).HasMaxLength(100);
        identity.Property(x => x.Version).IsConcurrencyToken();

        var external = model.Entity<ExternalIdentity>();
        external.HasKey(x => x.Id);
        external.Property(x => x.Issuer).HasMaxLength(255);
        external.Property(x => x.Subject).HasMaxLength(255);
        external.HasIndex(x => new { x.Issuer, x.Subject }).IsUnique();
        external.HasIndex(x => new { x.Issuer, x.UserId }).IsUnique();
        external.HasOne<AuthIdentity>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        if (isMySql)
        {
            identity.Property(x => x.NormalizedEmail).UseCollation("utf8mb4_bin");
            external.Property(x => x.Issuer).UseCollation("utf8mb4_bin");
            external.Property(x => x.Subject).UseCollation("utf8mb4_bin");
        }

        var session = model.Entity<AuthSession>();
        session.HasKey(x => x.SessionId);
        session.Property(x => x.Version).IsConcurrencyToken();
        session.HasOne<AuthIdentity>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
        session.HasIndex(x => x.UserId);

        var refresh = model.Entity<RefreshCredential>();
        refresh.HasKey(x => x.Id);
        refresh.Property(x => x.TokenHash).HasMaxLength(64);
        refresh.HasIndex(x => x.TokenHash).IsUnique();
        refresh.HasOne<AuthSession>().WithMany().HasForeignKey(x => x.SessionId).OnDelete(DeleteBehavior.Restrict);

        var outbox = model.Entity<AuthOutboxMessage>();
        outbox.HasKey(x => x.OperationId);
        outbox.Property(x => x.Kind).HasMaxLength(64);
        outbox.Property(x => x.PayloadHash).HasMaxLength(64);
        outbox.HasIndex(x => new { x.PublishedAt, x.CreatedAt });

        var invitation = model.Entity<Invitation>();
        invitation.HasKey(x => x.Id);
        invitation.Property(x => x.TokenHash).HasMaxLength(64);
        invitation.Property(x => x.Type).HasMaxLength(64).IsRequired();
        invitation.HasIndex(x => x.TokenHash).IsUnique();
        invitation.HasOne<AuthIdentity>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Restrict);
    }
}
