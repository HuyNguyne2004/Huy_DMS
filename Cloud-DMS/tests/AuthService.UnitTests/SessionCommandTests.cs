using CloudDms.Auth.Application.Common.Exceptions;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Application.Common.Models;
using CloudDms.Auth.Application.Features.Sessions;
using Xunit;

namespace AuthService.UnitTests;
public sealed class SessionCommandTests
{
    private sealed class Sessions : IAuthSessionService
    {
        public string? Rotated; public string? Revoked; public int Revocations; public Exception? Failure;
        public SessionTokens Tokens = new(new("access", DateTimeOffset.UtcNow), "rotated", DateTimeOffset.UtcNow.AddDays(7)) { UserId = Guid.NewGuid() };
        public Task<SessionTokens> CreateAsync(Guid user, CancellationToken ct) => throw new NotSupportedException();
        public Task<SessionTokens> RotateAsync(string refresh, CancellationToken ct)
        { ct.ThrowIfCancellationRequested(); Rotated = refresh; return Failure is null ? Task.FromResult(Tokens) : Task.FromException<SessionTokens>(Failure); }
        public Task RevokeAsync(string refresh, CancellationToken ct)
        { ct.ThrowIfCancellationRequested(); Revocations++; Revoked = refresh; return Failure is null ? Task.CompletedTask : Task.FromException(Failure); }
    }
    [Fact]
    public async Task RefreshReturnsRotatedSessionForTheSuppliedCredential()
    {
        var sessions = new Sessions(); var result = await new RefreshSessionCommandHandler(sessions).Handle(new("original"), default);
        Assert.Equal(sessions.Tokens, result); Assert.Equal("original", sessions.Rotated);
    }
    [Theory] [InlineData(null)] [InlineData("")] [InlineData(" ")]
    public async Task RefreshWithoutCredentialIsUnauthenticated(string? token)
    {
        var sessions = new Sessions(); await Assert.ThrowsAsync<InvalidRefreshTokenException>(() => new RefreshSessionCommandHandler(sessions).Handle(new(token), default));
        Assert.Null(sessions.Rotated);
    }
    [Fact]
    public async Task LogoutRevokesTheSuppliedCredential()
    {
        var sessions = new Sessions(); await new LogoutSessionCommandHandler(sessions).Handle(new("original"), default);
        Assert.Equal("original", sessions.Revoked); Assert.Equal(1, sessions.Revocations);
    }
    [Theory] [InlineData(null)] [InlineData("")] [InlineData(" ")]
    public async Task LogoutWithoutCredentialCompletesWithoutRevocation(string? token)
    {
        var sessions = new Sessions(); await new LogoutSessionCommandHandler(sessions).Handle(new(token), default); Assert.Equal(0, sessions.Revocations);
    }
    [Fact]
    public async Task SessionSecurityFailuresPropagateToTheApiMapping()
    {
        var sessions = new Sessions { Failure = new SecurityUnavailableException() };
        await Assert.ThrowsAsync<SecurityUnavailableException>(() => new RefreshSessionCommandHandler(sessions).Handle(new("original"), default));
        await Assert.ThrowsAsync<SecurityUnavailableException>(() => new LogoutSessionCommandHandler(sessions).Handle(new("original"), default));
    }
    [Fact]
    public async Task SessionCommandsPreserveCancellation()
    {
        var sessions = new Sessions(); using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new RefreshSessionCommandHandler(sessions).Handle(new("original"), cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new LogoutSessionCommandHandler(sessions).Handle(new("original"), cancellation.Token));
    }
}
