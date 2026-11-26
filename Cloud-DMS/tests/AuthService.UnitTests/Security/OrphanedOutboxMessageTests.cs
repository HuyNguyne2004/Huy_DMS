using System.Text.Json;
using CloudDms.Auth.Domain.Entities;
using CloudDms.Auth.Infrastructure.Persistence;
using CloudDms.Auth.Infrastructure.Security;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AuthService.UnitTests.Security;

/// <summary>
/// Kiểm tra AuthRecoveryProjectionBuilder xử lý đúng bản ghi OutboxMessage mồ côi
/// (UserId không còn trong Identities) — root cause của lỗi HTTP 503 cố định.
/// </summary>
public sealed class OrphanedOutboxMessageTests : IAsyncDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly AuthDbContext _db;

    public OrphanedOutboxMessageTests()
    {
        _connection.Open();
        _db = new(new DbContextOptionsBuilder<AuthDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();
    }

    // Bản ghi mồ côi đã published (PublishedAt != null) → phải bỏ qua, không throw.
    [Fact]
    public async Task BuildAsync_OrphanedPublishedMessage_IsSkippedWithoutThrowing()
    {
        var deletedUserId = Guid.NewGuid();
        var operationId = Guid.NewGuid();
        // Tạo message mồ côi — UserId không có Identity tương ứng.
        _db.OutboxMessages.Add(new AuthOutboxMessage
        {
            OperationId = operationId,
            UserId = deletedUserId,
            Kind = "IdentityProvisioned",
            Payload = JsonSerializer.Serialize(new
            {
                userId = deletedUserId.ToString("N"),
                identityVersion = 1L,
                active = true,
                ready = true,
                sessionGeneration = 0L
            }),
            PayloadHash = AuthRecoveryProjectionBuilder.Hash(JsonSerializer.Serialize(new
            {
                userId = deletedUserId.ToString("N"),
                identityVersion = 1L,
                active = true,
                ready = true,
                sessionGeneration = 0L
            })),
            Version = 1,
            CreatedAt = DateTimeOffset.UtcNow.AddDays(-1),
            PublishedAt = DateTimeOffset.UtcNow.AddDays(-1), // đã published
            ProjectionAppliedAt = DateTimeOffset.UtcNow.AddDays(-1),
            Result = "ok"
        });
        await _db.SaveChangesAsync();

        var builder = new AuthRecoveryProjectionBuilder(_db, new AuthRecoveryBatchLimiter(), DateTimeOffset.UtcNow);

        // Không được throw — đây là điểm kiểm tra chính
        await builder.BuildAsync(CancellationToken.None);

        // Message mồ côi đã bị bỏ qua: không có entry nào cho UserId đó
        Assert.DoesNotContain(builder.Entries.Keys, k => k.Contains(deletedUserId.ToString("N")));
    }

    // Bản ghi mồ côi CHƯA published (PublishedAt == null) → phải throw vì đây là lỗi toàn vẹn.
    [Fact]
    public async Task BuildAsync_OrphanedUnpublishedMessage_ThrowsSecurityUnavailable()
    {
        var deletedUserId = Guid.NewGuid();
        var operationId = Guid.NewGuid();
        _db.OutboxMessages.Add(new AuthOutboxMessage
        {
            OperationId = operationId,
            UserId = deletedUserId,
            Kind = "IdentityProvisioned",
            Payload = JsonSerializer.Serialize(new
            {
                userId = deletedUserId.ToString("N"),
                identityVersion = 1L,
                active = true,
                ready = true,
                sessionGeneration = 0L
            }),
            PayloadHash = string.Empty,
            Version = 1,
            CreatedAt = DateTimeOffset.UtcNow,
            PublishedAt = null, // chưa published — đây là lỗi toàn vẹn thực sự
            Result = string.Empty
        });
        await _db.SaveChangesAsync();

        var builder = new AuthRecoveryProjectionBuilder(_db, new AuthRecoveryBatchLimiter(), DateTimeOffset.UtcNow);

        await Assert.ThrowsAsync<CloudDms.Auth.Application.Common.Exceptions.SecurityUnavailableException>(
            () => builder.BuildAsync(CancellationToken.None));
    }

    public async ValueTask DisposeAsync() { await _db.DisposeAsync(); _connection.Dispose(); }
}
