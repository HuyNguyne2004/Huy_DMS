using System.Text.Json;
using CloudDms.Auth.Application.Common.Exceptions;
using CloudDms.Auth.Domain.Entities;
using CloudDms.Auth.Infrastructure.Persistence;
using CloudDms.Auth.Infrastructure.Security;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AuthService.UnitTests.Security;

/// <summary>
/// Nhận lời mời và đặt lại mật khẩu ghi IdentityProvisioned mới ở cùng Version do DMS cấp,
/// nên message cũ cùng Version trở thành ảnh chụp lịch sử lệch trạng thái hiện tại.
/// </summary>
public sealed class SupersededIdentityMessageTests : IAsyncDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly AuthDbContext _db;

    public SupersededIdentityMessageTests()
    {
        _connection.Open();
        _db = new(new DbContextOptionsBuilder<AuthDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();
    }

    private static AuthOutboxMessage Message(Guid userId, Guid operationId, bool ready, long sessionGeneration, bool published)
    {
        var payload = JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            userId = userId.ToString("N"),
            active = true,
            ready,
            identityVersion = 1L,
            sessionGeneration,
            complete = true
        });
        return new AuthOutboxMessage
        {
            OperationId = operationId,
            UserId = userId,
            Kind = "IdentityProvisioned",
            Payload = payload,
            PayloadHash = AuthRecoveryProjectionBuilder.Hash(payload),
            Version = 1,
            Result = "{}",
            CreatedAt = DateTimeOffset.UtcNow.AddMinutes(published ? -10 : 0),
            PublishedAt = published ? DateTimeOffset.UtcNow.AddMinutes(-10) : null,
            ProjectionAppliedAt = DateTimeOffset.UtcNow.AddMinutes(published ? -10 : 0)
        };
    }

    // Luồng nhận lời mời: message provisioning cũ (ready=false) đã published vẫn nằm cùng Version
    // với message nhận lời mời (ready=true) → không được chặn recovery.
    [Fact]
    public async Task BuildAsync_SupersededMessageAtSameVersion_DoesNotThrow()
    {
        var userId = Guid.NewGuid();
        var accept = Guid.NewGuid();
        _db.Identities.Add(new AuthIdentity
        {
            UserId = userId,
            NormalizedEmail = "user@local.com",
            IsActive = true,
            Version = 1,
            SessionGeneration = 1,
            Ready = true,
            PendingOperationId = accept
        });
        _db.OutboxMessages.Add(Message(userId, Guid.NewGuid(), ready: false, sessionGeneration: 0, published: true));
        _db.OutboxMessages.Add(Message(userId, accept, ready: true, sessionGeneration: 1, published: false));
        await _db.SaveChangesAsync();

        var builder = new AuthRecoveryProjectionBuilder(_db, new AuthRecoveryBatchLimiter(), DateTimeOffset.UtcNow);

        await builder.BuildAsync(CancellationToken.None);

        Assert.Contains("auth:identity:" + userId.ToString("N"), builder.Entries.Keys);
    }

    // Không có message nào ở Version hiện hành chứng thực trạng thái identity → vẫn phải chặn.
    [Fact]
    public async Task BuildAsync_NoMessageMirrorsCurrentState_Throws()
    {
        var userId = Guid.NewGuid();
        _db.Identities.Add(new AuthIdentity
        {
            UserId = userId,
            NormalizedEmail = "user@local.com",
            IsActive = true,
            Version = 1,
            SessionGeneration = 1,
            Ready = true
        });
        _db.OutboxMessages.Add(Message(userId, Guid.NewGuid(), ready: false, sessionGeneration: 0, published: true));
        await _db.SaveChangesAsync();

        var builder = new AuthRecoveryProjectionBuilder(_db, new AuthRecoveryBatchLimiter(), DateTimeOffset.UtcNow);

        await Assert.ThrowsAsync<SecurityUnavailableException>(() => builder.BuildAsync(CancellationToken.None));
    }

    public async ValueTask DisposeAsync() { await _db.DisposeAsync(); _connection.Dispose(); }
}
