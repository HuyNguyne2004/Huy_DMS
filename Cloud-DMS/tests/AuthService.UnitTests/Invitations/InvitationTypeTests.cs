using CloudDms.Auth.Application.Common.Exceptions;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Application.Common.Models;
using CloudDms.Auth.Application.Features.Identities;
using CloudDms.Auth.Application.Features.Invitations;
using CloudDms.Auth.Domain.Entities;
using CloudDms.Auth.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AuthService.UnitTests.Invitations;

public sealed class InvitationTypeTests : IAsyncDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly AuthDbContext _db;

    public InvitationTypeTests()
    {
        _connection.Open();
        _db = new(new DbContextOptionsBuilder<AuthDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();
    }

    // ── Minimal stubs ───────────────────────────────────────────────────────────

    private sealed class AlwaysReady : ISecurityReadiness
    {
        public Task<string> AssertReadyAsync(CancellationToken ct) => Task.FromResult("ready");
    }

    private sealed class AlwaysProvisioned : IProvisioningReadiness
    {
        public Task AssertReadyAsync(Guid userId, long v, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class FakeHasher : IPasswordHasher
    {
        public string Hash(string pw) => "hashed:" + pw;
        public bool Verify(string pw, string hash) => hash == "hashed:" + pw;
    }

    private sealed class FakeKey : ICredentialMutationKey
    {
        public string Hash(string input) => "keyhash";
    }

    private sealed class FakePublication : IIdentityPublication
    {
        public Task PublishAsync(Guid userId, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class FakeSessionService : IAuthSessionService
    {
        public Task<SessionTokens> CreateAsync(Guid userId, CancellationToken ct) =>
            Task.FromResult(new SessionTokens(new AccessTokenResult("tok", DateTimeOffset.UtcNow.AddHours(1)), "refresh", DateTimeOffset.UtcNow.AddHours(1)) { UserId = userId });

        public Task<SessionTokens> CreateAsync(Guid userId, AuthIdentityState expectedIdentity, CancellationToken ct) =>
            Task.FromResult(new SessionTokens(new AccessTokenResult("tok", DateTimeOffset.UtcNow.AddHours(1)), "refresh", DateTimeOffset.UtcNow.AddHours(1)) { UserId = userId });

        public Task<SessionTokens> RotateAsync(string refreshToken, CancellationToken ct) => throw new NotSupportedException();
        public Task RevokeAsync(string refreshToken, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class FakeStateStore : IAuthIdentityStateStore
    {
        public Task<string> BlockAsync(Guid user, Guid operation, long version, Guid? pending, CancellationToken ct) =>
            Task.FromResult("unit-fixture");

        public Task<AuthIdentityState> ReadCurrentAsync(Guid user, CancellationToken ct) =>
            Task.FromResult(new AuthIdentityState(user, true, true, 1) { SessionGeneration = 1 });
    }

    private AcceptInvitationCommandHandler MakeHandler() =>
        new(_db, new FakeStateStore(), new FakeHasher(), new FakeKey(), new FakePublication(), new FakeSessionService(), new AlwaysReady(), new AlwaysProvisioned(), TimeProvider.System);

    // Seeds an identity that has been provisioned and published (ready for accept)
    private async Task<AuthIdentity> SeedProvisionedIdentityAsync(Guid userId, bool isActive = true)
    {
        var identity = new AuthIdentity
        {
            UserId = userId,
            NormalizedEmail = $"user{userId:N}@example.test",
            IsActive = isActive,
            Version = 1,
            Ready = false,
            PendingOperationId = null
        };
        _db.Identities.Add(identity);

        // Outbox: a published + projected IdentityProvisioned event (required by the handler's guard)
        _db.OutboxMessages.Add(new AuthOutboxMessage
        {
            OperationId = Guid.NewGuid(),
            UserId = userId,
            Kind = "IdentityProvisioned",
            Version = 1,
            PayloadHash = "dummy",
            Payload = "{}",
            Result = "{}",
            CreatedAt = DateTimeOffset.UtcNow,
            PublishedAt = DateTimeOffset.UtcNow,
            ProjectionAppliedAt = DateTimeOffset.UtcNow
        });

        await _db.SaveChangesAsync(CancellationToken.None);
        return identity;
    }

    private static string MakeRawToken() =>
        Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    private static string ComputeTokenHash(string rawToken) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(rawToken))).ToLowerInvariant();

    // ── Tests ──────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("TenantAdminInvitation")]
    [InlineData("DepartmentAdminInvitation")]
    [InlineData("EmployeeInvitation")]
    public async Task Accept_EachOfThreeTypes_SetsPasswordAndActivates(string invType)
    {
        var userId = Guid.NewGuid();
        await SeedProvisionedIdentityAsync(userId);

        var rawToken = MakeRawToken();
        var tokenHash = ComputeTokenHash(rawToken);
        _db.Invitations.Add(new Invitation
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            TokenHash = tokenHash,
            Type = invType,          // <-- requires Invitation.Type
            ExpiresAt = DateTimeOffset.UtcNow.AddHours(48)
        });
        await _db.SaveChangesAsync(CancellationToken.None);

        var handler = MakeHandler();
        var tokens = await handler.Handle(new AcceptInvitationCommand(rawToken, "NewP@ssword1!"), CancellationToken.None);

        var identity = await _db.Identities.SingleAsync(x => x.UserId == userId);
        Assert.True(identity.Ready);
        Assert.NotNull(identity.PasswordHash);
        var inv = await _db.Invitations.SingleAsync(x => x.TokenHash == tokenHash);
        Assert.NotNull(inv.AcceptedAt);
        Assert.NotNull(tokens);
    }

    [Fact]
    public async Task Accept_UsedInvitation_Rejected()
    {
        var userId = Guid.NewGuid();
        await SeedProvisionedIdentityAsync(userId);

        var rawToken = MakeRawToken();
        var tokenHash = ComputeTokenHash(rawToken);
        _db.Invitations.Add(new Invitation
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            TokenHash = tokenHash,
            Type = "EmployeeInvitation",
            ExpiresAt = DateTimeOffset.UtcNow.AddHours(48),
            AcceptedAt = DateTimeOffset.UtcNow.AddHours(-1)   // already used
        });
        await _db.SaveChangesAsync(CancellationToken.None);

        var handler = MakeHandler();
        await Assert.ThrowsAsync<InvalidLoginException>(() =>
            handler.Handle(new AcceptInvitationCommand(rawToken, "NewP@ssword1!"), CancellationToken.None));
    }

    [Fact]
    public async Task Accept_ExpiredInvitation_Rejected()
    {
        var userId = Guid.NewGuid();
        await SeedProvisionedIdentityAsync(userId);

        var rawToken = MakeRawToken();
        var tokenHash = ComputeTokenHash(rawToken);
        _db.Invitations.Add(new Invitation
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            TokenHash = tokenHash,
            Type = "EmployeeInvitation",
            ExpiresAt = DateTimeOffset.UtcNow.AddHours(-1)   // expired
        });
        await _db.SaveChangesAsync(CancellationToken.None);

        var handler = MakeHandler();
        await Assert.ThrowsAsync<InvalidLoginException>(() =>
            handler.Handle(new AcceptInvitationCommand(rawToken, "NewP@ssword1!"), CancellationToken.None));
    }

    [Fact]
    public async Task Accept_InvitationOfDeactivatedIdentity_Rejected()
    {
        var userId = Guid.NewGuid();
        await SeedProvisionedIdentityAsync(userId, isActive: false);   // deactivated

        var rawToken = MakeRawToken();
        var tokenHash = ComputeTokenHash(rawToken);
        _db.Invitations.Add(new Invitation
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            TokenHash = tokenHash,
            Type = "EmployeeInvitation",
            ExpiresAt = DateTimeOffset.UtcNow.AddHours(48)
        });
        await _db.SaveChangesAsync(CancellationToken.None);

        var handler = MakeHandler();
        await Assert.ThrowsAsync<SecurityUnavailableException>(() =>
            handler.Handle(new AcceptInvitationCommand(rawToken, "NewP@ssword1!"), CancellationToken.None));
    }

    [Fact]
    public async Task Validate_UnknownToken_ReturnsGenericError()
    {
        // Seed an identity + invitation with a known token so the lookup infrastructure is functional
        var userId = Guid.NewGuid();
        await SeedProvisionedIdentityAsync(userId);

        var knownRaw = MakeRawToken();
        _db.Invitations.Add(new Invitation
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            TokenHash = ComputeTokenHash(knownRaw),
            Type = "EmployeeInvitation",
            ExpiresAt = DateTimeOffset.UtcNow.AddHours(48)
        });
        await _db.SaveChangesAsync(CancellationToken.None);

        var unknownToken = MakeRawToken();
        var handler = new ValidateInvitationQueryHandler(_db, new AlwaysReady(), TimeProvider.System);
        // Should return null without revealing that the other token or email exists
        ValidateInvitationResult? result = await handler.Handle(new ValidateInvitationQuery(unknownToken), CancellationToken.None);

        Assert.Null(result);
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        await _connection.DisposeAsync();
    }
}
