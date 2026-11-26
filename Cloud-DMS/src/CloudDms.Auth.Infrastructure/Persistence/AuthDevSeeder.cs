using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CloudDms.Auth.Infrastructure.Persistence;

public static class AuthDevSeeder
{
    // UserId cố định để DMS seeder và Auth seeder dùng chung một Id.
    public static readonly Guid SysAdminUserId = new("a1b2c3d4-0000-0000-0000-000000000001");
    private static readonly Guid SeedOperationId = new("a1b2c3d4-0000-0000-0000-000000000002");

    // Đọc từ user-secrets: Dev:SysAdminPassword (không commit credential vào repo).
    public static async Task SeedAsync(
        IAuthDbContext db,
        IPasswordHasher passwordHasher,
        TimeProvider time,
        ILogger logger,
        string password,
        CancellationToken ct = default)
    {
        var rawEmail = Environment.GetEnvironmentVariable("DEV_SYSADMIN_EMAIL")?.Trim() is { Length: > 0 } envEmail
            ? envEmail
            : "sysadmin@local.com";
        var email = rawEmail.ToUpperInvariant();

        // Khóa idempotent là UserId cố định — thứ duy nhất thật sự. Kiểm tra theo email khiến việc đổi
        // DEV_SYSADMIN_EMAIL chèn lần hai với cùng khóa chính, làm vỡ khởi động Auth API.
        var exists = await db.Identities.AnyAsync(x => x.UserId == SysAdminUserId || x.NormalizedEmail == email, ct);
        if (exists) return;

        var now = time.GetUtcNow();
        var passwordHash = passwordHasher.Hash(password);

        var identity = new AuthIdentity
        {
            UserId = SysAdminUserId,
            NormalizedEmail = email,
            IsActive = true,
            Version = 1,
            SessionGeneration = 1,
            PasswordHash = passwordHash,
            CredentialVerifiedAt = now,
            InvitationAcceptedAt = now,
            Ready = true,
            PendingOperationId = SeedOperationId,
        };

        // Payload phải khớp chính xác với identity state để qua validation trong recovery và PublishHeldAsync.
        var payload = JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            userId = SysAdminUserId.ToString("N"),
            active = true,
            ready = true,
            identityVersion = 1L,
            sessionGeneration = 1L,
            complete = true,
            generation = SeedOperationId.ToString("N"),
            operationId = SeedOperationId.ToString("N"),
        });
        var payloadHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();

        var outboxMessage = new AuthOutboxMessage
        {
            OperationId = SeedOperationId,
            UserId = SysAdminUserId,
            Kind = "IdentityProvisioned",
            Version = 1,
            Payload = payload,
            PayloadHash = payloadHash,
            Result = "{}",
            CreatedAt = now,
            // ProjectionAppliedAt != null: báo cho PublishHeldAsync biết Redis đã có state (do recovery ghi).
            // PublishedAt = null: để FinalizeAsync chạy, clear PendingOperationId và đánh dấu published.
            ProjectionAppliedAt = now,
            PublishedAt = null,
        };

        db.Identities.Add(identity);
        db.OutboxMessages.Add(outboxMessage);
        await db.SaveChangesAsync(ct);

        logger.LogInformation("Dev seed: tạo tài khoản sysadmin@local.com (UserId={UserId}).", SysAdminUserId);
    }
}
