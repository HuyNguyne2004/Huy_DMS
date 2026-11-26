using CloudDms.Auth.Application.Features.Identities;
using CloudDms.Auth.Domain.Entities;
using CloudDms.Auth.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AuthService.UnitTests.Identities;

/// <summary>
/// DMS không có cách nào biết tài khoản đã kích hoạt hay chưa — nó không bao giờ ghi
/// EmailConfirmed/LastLoginAt. Auth là nguồn sự thật, nên phải trả được trạng thái này ra
/// để DMS không xóa cứng một tài khoản đang dùng thật khi hủy lời mời.
/// </summary>
public sealed class GetIdentityActivationQueryTests : IAsyncDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly AuthDbContext _db;

    public GetIdentityActivationQueryTests()
    {
        _connection.Open();
        _db = new(new DbContextOptionsBuilder<AuthDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();
    }

    private async Task<Guid> SeedAsync(bool ready, DateTimeOffset? acceptedAt)
    {
        var userId = Guid.NewGuid();
        _db.Identities.Add(new AuthIdentity
        {
            UserId = userId,
            NormalizedEmail = $"{userId:N}@local.com",
            IsActive = true,
            Version = 1,
            SessionGeneration = ready ? 1 : 0,
            Ready = ready,
            InvitationAcceptedAt = acceptedAt
        });
        await _db.SaveChangesAsync();
        return userId;
    }

    private Task<IdentityActivationState> AskAsync(Guid userId) =>
        new GetIdentityActivationQueryHandler(_db).Handle(new GetIdentityActivationQuery(userId), CancellationToken.None);

    [Fact]
    public async Task AcceptedInvitation_IsActivated()
    {
        var userId = await SeedAsync(ready: true, acceptedAt: DateTimeOffset.UtcNow);

        var state = await AskAsync(userId);

        Assert.True(state.Exists);
        Assert.True(state.Activated);
    }

    // Ready=true là cờ "đăng nhập được" của Auth; thiên về an toàn nên vẫn tính là đã kích hoạt.
    [Fact]
    public async Task ReadyWithoutAcceptedTimestamp_IsActivated()
    {
        var userId = await SeedAsync(ready: true, acceptedAt: null);

        var state = await AskAsync(userId);

        Assert.True(state.Activated);
    }

    [Fact]
    public async Task InvitedButNeverAccepted_IsNotActivated()
    {
        var userId = await SeedAsync(ready: false, acceptedAt: null);

        var state = await AskAsync(userId);

        Assert.True(state.Exists);
        Assert.False(state.Activated);
    }

    [Fact]
    public async Task UnknownUser_DoesNotExistAndIsNotActivated()
    {
        var state = await AskAsync(Guid.NewGuid());

        Assert.False(state.Exists);
        Assert.False(state.Activated);
    }

    public async ValueTask DisposeAsync() { await _db.DisposeAsync(); _connection.Dispose(); }
}
