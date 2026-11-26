using System.Security.Cryptography;
using CloudDms.Auth.Application.Common.Exceptions;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Application.Common.Models;
using CloudDms.Auth.Application.Features.Login;
using CloudDms.Auth.Domain.Entities;
using CloudDms.Auth.Infrastructure.Persistence;
using CloudDms.Auth.Infrastructure.Security;
using CloudDms.Auth.Infrastructure.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AuthService.UnitTests;
public sealed class LoginPolicyTests : IAsyncDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:"); private readonly AuthDbContext _db;
    private readonly BCryptPasswordHasher _hasher = new(10); private readonly LoginPasswordPolicy _policy;
    private readonly LoginEmailKey _keys = new(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
    private readonly Attempts _attempts = new(); private readonly Identities _identities = new(); private readonly Sessions _sessions = new();
    public LoginPolicyTests() { _connection.Open(); _db = new(new DbContextOptionsBuilder<AuthDbContext>().UseSqlite(_connection).Options); _db.Database.EnsureCreated(); _policy = new(_hasher.Hash("dummy-password")); }
    private sealed class Attempts : ILoginAttemptStore
    {
        public LoginAttemptState State = new(true, 0, null); public Action? OnComplete; public Exception? Error;
        public Task<LoginAttemptState> GetAsync(string key, CancellationToken ct) => Error is null ? Task.FromResult(State) : Task.FromException<LoginAttemptState>(Error);
        public Task<LoginAttemptState> CompleteAsync(string key, bool valid, CancellationToken ct) { OnComplete?.Invoke(); return GetAsync(key, ct); }
    }
    private sealed class Identities : IAuthIdentityStateStore
    {
        public AuthIdentityState? State;
        public Task<AuthIdentityState> ReadCurrentAsync(Guid user, CancellationToken ct) => Task.FromResult(State ?? new(user, true, true, 1));
        public Task<string> BlockAsync(Guid user, Guid op, long ver, Guid? pending, CancellationToken ct) => throw new NotSupportedException();
    }
    private sealed class Sessions : IAuthSessionService
    {
        public int Created;
        public Task<SessionTokens> CreateAsync(Guid user, CancellationToken ct) { Created++; return Task.FromResult(new SessionTokens(new("access", DateTimeOffset.UtcNow), "refresh", DateTimeOffset.UtcNow.AddDays(7)) { UserId = user }); }
        public Task<SessionTokens> CreateAsync(Guid user, AuthIdentityState expected, CancellationToken ct) { Assert.Equal(user, expected.UserId); return CreateAsync(user, ct); }
        public Task<SessionTokens> RotateAsync(string refresh, CancellationToken ct) => throw new NotSupportedException();
        public Task RevokeAsync(string refresh, CancellationToken ct) => throw new NotSupportedException();
    }
    private sealed class ObservedHasher(IPasswordHasher real, string expectedHash) : IPasswordHasher
    {
        public bool Verified;
        public string Hash(string password) => real.Hash(password);
        public bool Verify(string password, string hash) { Assert.Equal(expectedHash, hash); Verified = true; return real.Verify(password, hash); }
    }
    private LoginCommandHandler Handler(IPasswordHasher? hasher = null) => new(_db, _attempts, _identities, _sessions, hasher ?? _hasher, _keys, _policy);
    private async Task<AuthIdentity> SeedAsync(bool active = true)
    {
        var identity = new AuthIdentity { UserId = Guid.NewGuid(), NormalizedEmail = "USER+ALIAS@EXAMPLE.TEST", IsActive = active, Ready = true, Version = 1, PasswordHash = _hasher.Hash("correct-password") };
        _db.Identities.Add(identity); await _db.SaveChangesAsync(); return identity;
    }
    [Fact] public async Task NormalizedLoginCreatesSessionAndKeysDoNotRevealEmail()
    {
        var identity = await SeedAsync(); var result = await Handler().Handle(new(" user+alias@Example.Test ", "correct-password"), default);
        Assert.Equal(identity.UserId, result.UserId); Assert.Equal(1, _sessions.Created);
        Assert.Equal(_keys.Compute("USER+ALIAS@EXAMPLE.TEST"), _keys.Compute(" user+alias@Example.Test "));
        Assert.NotEqual(_keys.Compute("USER@EXAMPLE.TEST"), _keys.Compute("USER+ALIAS@EXAMPLE.TEST")); Assert.Matches("^[a-f0-9]{64}$", _keys.Compute("user@example.test"));
    }
    [Fact] public async Task UnknownEmailUsesDummyBcryptAndGenericFailure()
    {
        var observed = new ObservedHasher(_hasher, _policy.DummyPasswordHash);
        await Assert.ThrowsAsync<InvalidLoginException>(() => Handler(observed).Handle(new("unknown@example.test", "wrong"), default));
        Assert.True(observed.Verified); Assert.Equal(0, _sessions.Created);
    }
    [Fact] public async Task UnknownEmailCannotAuthenticateEvenWhenDummyPasswordMatches()
    {
        await Assert.ThrowsAsync<InvalidLoginException>(() => Handler().Handle(new("unknown@example.test", "dummy-password"), default)); Assert.Equal(0, _sessions.Created);
    }
    [Fact] public async Task LockedCompletionAfterBcryptPreventsSession()
    {
        await SeedAsync(); _attempts.OnComplete = () => _attempts.State = new(false, 5, DateTimeOffset.UtcNow.AddMinutes(30)) { RetryAfterSeconds = 1800 };
        var error = await Assert.ThrowsAsync<LoginLockedException>(() => Handler().Handle(new("user+alias@example.test", "correct-password"), default)); Assert.Equal(1800, error.RetryAfterSeconds); Assert.Equal(0, _sessions.Created);
    }
    [Theory] [InlineData("inactive")] [InlineData("stale")] [InlineData("generation")] [InlineData("unready")]
    public async Task CurrentRedisIdentityMustAllowSuccessfulPassword(string state)
    {
        var user = await SeedAsync(); _identities.State = new(user.UserId, state != "inactive", state != "unready", state == "stale" ? 2 : 1) { SessionGeneration = state == "generation" ? 1 : 0 };
        if (state == "inactive") await Assert.ThrowsAsync<InvalidLoginException>(() => Handler().Handle(new(user.NormalizedEmail, "correct-password"), default));
        else await Assert.ThrowsAsync<SecurityUnavailableException>(() => Handler().Handle(new(user.NormalizedEmail, "correct-password"), default));
        Assert.Equal(0, _sessions.Created);
    }
    [Fact] public async Task IdentityChangedDuringPasswordCheckCannotCreateSession()
    {
        var user = await SeedAsync(); _attempts.OnComplete = () => { user.IsActive = false; _db.SaveChanges(); };
        await Assert.ThrowsAsync<InvalidLoginException>(() => Handler().Handle(new(user.NormalizedEmail, "correct-password"), default)); Assert.Equal(0, _sessions.Created);
    }
    [Fact] public async Task RedisFailureDoesNotFallBackToDatabase()
    {
        var user = await SeedAsync(); _attempts.Error = new SecurityUnavailableException();
        await Assert.ThrowsAsync<SecurityUnavailableException>(() => Handler().Handle(new(user.NormalizedEmail, "correct-password"), default)); Assert.Equal(0, _sessions.Created);
    }
    [Fact] public async Task DatabaseFailureDoesNotCreateSession()
    {
        await _connection.CloseAsync(); await Assert.ThrowsAnyAsync<Exception>(() => Handler().Handle(new("user@example.test", "correct-password"), default)); Assert.Equal(0, _sessions.Created);
    }
    [Fact] public async Task InactiveIdentityCannotAuthenticate()
    {
        var user = await SeedAsync(false); await Assert.ThrowsAsync<InvalidLoginException>(() => Handler().Handle(new(user.NormalizedEmail, "correct-password"), default)); Assert.Equal(0, _sessions.Created);
    }
    [Fact] public async Task AlreadyLockedAccountSkipsCompleteAndDoesNotExtendWindow()
    {
        // When GetAsync already returns locked, CompleteAsync must not be called (would reset the Redis TTL).
        await SeedAsync(); _attempts.State = new(false, 5, DateTimeOffset.UtcNow.AddMinutes(30)) { RetryAfterSeconds = 1800 };
        var completed = false; _attempts.OnComplete = () => completed = true;
        var error = await Assert.ThrowsAsync<LoginLockedException>(() => Handler().Handle(new("user+alias@example.test", "correct-password"), default));
        Assert.Equal(1800, error.RetryAfterSeconds); Assert.False(completed, "CompleteAsync must not be called while account is locked"); Assert.Equal(0, _sessions.Created);
    }
    public async ValueTask DisposeAsync() { await _db.DisposeAsync(); await _connection.DisposeAsync(); }
}
