using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Domain.Entities;
using CloudDms.Auth.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AuthService.UnitTests.Persistence;

/// <summary>
/// Seeder chèn identity bằng UserId cố định nhưng lại kiểm tra tồn tại bằng email. Khi máy đã có
/// tài khoản sysadmin dưới email khác (ví dụ DEV_SYSADMIN_EMAIL từng được đặt khác), kiểm tra theo
/// email không khớp nên seeder chèn lần hai với cùng khóa chính → vỡ lúc khởi động Auth API →
/// security recovery không bao giờ mở → mọi đăng nhập báo "hệ thống xác thực chưa sẵn sàng".
/// Khóa idempotent phải là UserId cố định, vì đó mới là thứ duy nhất.
/// </summary>
public sealed class AuthDevSeederIdempotencyTests : IAsyncDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly AuthDbContext _db;

    private sealed class FakeHasher : IPasswordHasher
    {
        public string Hash(string password) => "hashed:" + password;
        public bool Verify(string password, string hash) => hash == "hashed:" + password;
    }

    public AuthDevSeederIdempotencyTests()
    {
        _connection.Open();
        _db = new(new DbContextOptionsBuilder<AuthDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();
    }

    private Task SeedAsync() => AuthDevSeeder.SeedAsync(
        _db, new FakeHasher(), TimeProvider.System, NullLogger.Instance, "Dev@Password123", CancellationToken.None);

    [Fact]
    public async Task SeedAsync_SysAdminIdAlreadyTakenByAnotherEmail_DoesNotInsertAgain()
    {
        _db.Identities.Add(new AuthIdentity
        {
            UserId = AuthDevSeeder.SysAdminUserId,
            NormalizedEmail = "SOMEONE.ELSE@GMAIL.COM",
            IsActive = true,
            Version = 1,
            SessionGeneration = 1,
            Ready = true
        });
        await _db.SaveChangesAsync();

        await SeedAsync();

        var rows = await _db.Identities.CountAsync(x => x.UserId == AuthDevSeeder.SysAdminUserId);
        Assert.Equal(1, rows);
        Assert.Equal("SOMEONE.ELSE@GMAIL.COM",
            (await _db.Identities.SingleAsync(x => x.UserId == AuthDevSeeder.SysAdminUserId)).NormalizedEmail);
    }

    [Fact]
    public async Task SeedAsync_RunTwice_IsNoOpTheSecondTime()
    {
        await SeedAsync();
        await SeedAsync();

        Assert.Equal(1, await _db.Identities.CountAsync(x => x.UserId == AuthDevSeeder.SysAdminUserId));
        Assert.Equal(1, await _db.OutboxMessages.CountAsync(x => x.UserId == AuthDevSeeder.SysAdminUserId));
    }

    [Fact]
    public async Task SeedAsync_EmptyDatabase_CreatesSysAdmin()
    {
        await SeedAsync();

        var identity = await _db.Identities.SingleAsync(x => x.UserId == AuthDevSeeder.SysAdminUserId);
        Assert.True(identity.Ready);
        Assert.True(identity.IsActive);
    }

    public async ValueTask DisposeAsync() { await _db.DisposeAsync(); _connection.Dispose(); }
}
