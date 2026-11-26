using CloudDms.Auth.Application.Features.Identities;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
namespace AuthService.UnitTests;
public sealed class IdentityProvisioningTests : IAsyncDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly AuthDbContext _db;
    public IdentityProvisioningTests() { _connection.Open(); _db = new(new DbContextOptionsBuilder<AuthDbContext>().UseSqlite(_connection).Options); _db.Database.EnsureCreated(); }
    private sealed class IdentityStore : IAuthIdentityStateStore
    {
        public Task<string> BlockAsync(Guid user, Guid operation, long version, Guid? pending, CancellationToken ct) => Task.FromResult("unit-fixture");
        public Task<CloudDms.Auth.Application.Common.Models.AuthIdentityState> ReadCurrentAsync(Guid user, CancellationToken ct) => throw new NotSupportedException();
    }
    private Task<IdentityProvisionResult> Provision(ProvisionIdentityCommand command) => new ProvisionIdentityCommandHandler(_db, new IdentityStore()).Handle(command, default);
    [Fact]
    public async Task SameOperationIsIdempotent()
    {
        var command = new ProvisionIdentityCommand(Guid.NewGuid(), Guid.NewGuid(), "USER@EXAMPLE.TEST", true, 1);
        var first = await Provision(command); var retry = await Provision(command);
        Assert.Equal(first.UserId, retry.UserId); Assert.Equal(first, retry);
        Assert.Single(await _db.Identities.ToListAsync()); Assert.Single(await _db.OutboxMessages.ToListAsync());
        Assert.False(first.Ready); Assert.Null((await _db.Identities.SingleAsync()).PasswordHash);
    }
    [Fact]
    public async Task OlderVersionCannotReactivateIdentity()
    {
        var user = Guid.NewGuid(); await Provision(new(Guid.NewGuid(), user, "USER@EXAMPLE.TEST", false, 4));
        var result = await Provision(new(Guid.NewGuid(), user, "USER@EXAMPLE.TEST", true, 3)); var identity = await _db.Identities.SingleAsync();
        Assert.False(identity.IsActive); Assert.Equal(4, result.Version); Assert.Equal(4, identity.Version);
    }
    [Fact]
    public async Task OperationPayloadConflictDoesNotMutate()
    {
        var command = new ProvisionIdentityCommand(Guid.NewGuid(), Guid.NewGuid(), "USER@EXAMPLE.TEST", false, 1); await Provision(command);
        await Assert.ThrowsAsync<IdentityProvisionConflictException>(() => Provision(command with { IsActive = true }));
        Assert.False((await _db.Identities.SingleAsync()).IsActive);
    }
    [Fact]
    public async Task SameVersionWithDifferentPayloadIsRejected()
    {
        var command = new ProvisionIdentityCommand(Guid.NewGuid(), Guid.NewGuid(), "USER@EXAMPLE.TEST", false, 1); await Provision(command);
        await Assert.ThrowsAsync<IdentityProvisionConflictException>(() => Provision(command with { OperationId = Guid.NewGuid(), IsActive = true }));
    }
    [Fact]
    public async Task EmailUniquenessDoesNotCreateAnotherIdentity()
    {
        await Provision(new(Guid.NewGuid(), Guid.NewGuid(), "USER@EXAMPLE.TEST", true, 1));
        await Assert.ThrowsAsync<IdentityProvisionConflictException>(() => Provision(new(Guid.NewGuid(), Guid.NewGuid(), "USER@EXAMPLE.TEST", true, 1)));
        Assert.Single(await _db.Identities.ToListAsync());
    }
    [Fact]
    public async Task IgnoredOlderEventOutboxContainsCurrentInactiveSnapshotWithoutCredentials()
    {
        var user = Guid.NewGuid(); await Provision(new(Guid.NewGuid(), user, "USER@EXAMPLE.TEST", false, 4));
        var old = new ProvisionIdentityCommand(Guid.NewGuid(), user, "USER@EXAMPLE.TEST", true, 3); await Provision(old);
        var message = await _db.OutboxMessages.SingleAsync(x => x.OperationId == old.OperationId);
        using var json = System.Text.Json.JsonDocument.Parse(message.Payload); var snapshot = json.RootElement;
        Assert.False(snapshot.GetProperty("active").GetBoolean()); Assert.Equal(4, snapshot.GetProperty("identityVersion").GetInt64());
        Assert.Equal(user.ToString("N"), snapshot.GetProperty("userId").GetString()); Assert.False(snapshot.TryGetProperty("passwordHash", out _));
    }
    [Theory][InlineData(0)][InlineData(-1)] public async Task NonpositiveVersionIsRejected(long version) => await Assert.ThrowsAsync<ArgumentException>(() => Provision(new(Guid.NewGuid(), Guid.NewGuid(), "USER@EXAMPLE.TEST", true, version)));
    public async ValueTask DisposeAsync() { await _db.DisposeAsync(); await _connection.DisposeAsync(); }
}
