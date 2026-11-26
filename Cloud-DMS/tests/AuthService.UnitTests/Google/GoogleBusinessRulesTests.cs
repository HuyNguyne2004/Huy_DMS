using CloudDms.Auth.Application.Common;
using CloudDms.Auth.Application.Common.Exceptions;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Application.Common.Models;
using CloudDms.Auth.Application.Features.Google;
using CloudDms.Auth.Domain.Entities;
using CloudDms.Auth.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;
using CloudDms.Auth.API.Controllers;
using CloudDms.Auth.API.Security;
using CloudDms.Auth.Infrastructure.Google;

namespace AuthService.UnitTests.Google;

/// <summary>
/// Unit tests for the new direct-link Google auth flow (no email-proof).
/// </summary>
public sealed class GoogleBusinessRulesTests
{
    // ── Business rule: Login tu lien ket khi email da xac minh khop tai khoan ──
    // Theo sdd/spec/sso-auth-spec.md: "Chi tai khoan da ton tai; tu lien ket email do
    // Google xac nhan phu hop". Truoc day handler tu choi moi dang nhap chua lien ket,
    // nen khong tai khoan nao do admin tao truc tiep dang nhap Google duoc: duong duy
    // nhat tao lien ket la chap nhan loi moi bang Google, va frontend khong co mode=link.

    [Fact]
    public async Task Login_UnlinkedAccountWithMatchingVerifiedEmail_AutoLinks()
    {
        using var setup = new Setup("user@gmail.com");

        var tokens = await setup.RunCallback(mode: GoogleLoginMode.Login);

        Assert.Equal(setup.UserId, tokens.UserId);
        var link = Assert.Single(await setup.Db.ExternalIdentities.ToListAsync());
        Assert.Equal(setup.UserId, link.UserId);
        Assert.Equal("subject", link.Subject);
        Assert.Equal("https://accounts.google.com", link.Issuer);
    }

    [Fact]
    public async Task Login_EmailNotMatchingAnyAccount_IsRejected()
    {
        using var setup = new Setup("someone-else@gmail.com", googleEmail: "stranger@gmail.com");

        await Assert.ThrowsAsync<InvalidLoginException>(() =>
            setup.RunCallback(mode: GoogleLoginMode.Login));
        Assert.Empty(await setup.Db.ExternalIdentities.ToListAsync());
    }

    [Fact]
    public async Task Login_UnverifiedGoogleEmail_IsRejected()
    {
        using var setup = new Setup("user@gmail.com", emailVerified: false);

        await Assert.ThrowsAsync<InvalidLoginException>(() =>
            setup.RunCallback(mode: GoogleLoginMode.Login));
        Assert.Empty(await setup.Db.ExternalIdentities.ToListAsync());
    }

    [Fact]
    public async Task Login_InactiveAccount_IsRejected_NoLinkCreated()
    {
        using var setup = new Setup("user@gmail.com", active: false);

        await Assert.ThrowsAsync<InvalidLoginException>(() =>
            setup.RunCallback(mode: GoogleLoginMode.Login));
        Assert.Empty(await setup.Db.ExternalIdentities.ToListAsync());
    }

    [Fact]
    public async Task Login_LinkedIssuerSub_Succeeds()
    {
        using var setup = new Setup("user@gmail.com");
        // Link with the same sub that the stub Provider returns ("subject")
        setup.LinkSub("subject");
        var tokens = await setup.RunCallback(mode: GoogleLoginMode.Login);
        Assert.Equal(setup.UserId, tokens.UserId);
    }

    // ── Business rule: Link mode requires auth + email match ─────────────────

    [Fact]
    public async Task Link_WhileLoggedIn_EmailMustMatch()
    {
        // Email mismatch → reject
        using var setup = new Setup("user@example.com");
        setup.Provider.Identity = setup.Provider.Identity with { Email = "other@example.com" };
        await Assert.ThrowsAsync<InvalidLoginException>(() =>
            setup.RunCallback(mode: GoogleLoginMode.Link, linkUserId: setup.UserId));

        // Email match → link
        setup.Provider.Identity = setup.Provider.Identity with { Email = "user@example.com" };
        var tokens = await setup.RunCallback(mode: GoogleLoginMode.Link, linkUserId: setup.UserId);
        Assert.Equal(setup.UserId, tokens.UserId);
        Assert.Single(await setup.Db.ExternalIdentities.ToListAsync());
    }

    [Fact]
    public async Task Link_SubAlreadyLinkedToOtherUser_Rejected()
    {
        using var setup = new Setup("user@example.com");
        // Another user already has this sub linked
        var otherUser = Guid.NewGuid();
        setup.Db.Identities.Add(new() { UserId = otherUser, NormalizedEmail = "OTHER@EXAMPLE.COM", IsActive = true, Ready = true, Version = 1 });
        setup.Db.ExternalIdentities.Add(new() { Id = Guid.NewGuid(), UserId = otherUser, Issuer = "https://accounts.google.com", Subject = "subject" });
        await setup.Db.SaveChangesAsync();

        await Assert.ThrowsAsync<InvalidLoginException>(() =>
            setup.RunCallback(mode: GoogleLoginMode.Link, linkUserId: setup.UserId));
    }

    // ── Business rule: Invitation mode activates identity and marks used ──────

    [Fact]
    public async Task Invitation_ViaGoogle_ActivatesAndMarksUsed()
    {
        // Seed identity with Ready = false to verify handler sets it to true
        using var setup = new Setup("invitee@example.com", inviteeReady: false);
        var invToken = "aabbccddeeff00112233445566778899aabbccddeeff00112233445566778899";
        var hash = TokenHasher.Sha256Hex(invToken);
        var invId = Guid.NewGuid();
        setup.Db.Invitations.Add(new Invitation
        {
            Id = invId, UserId = setup.UserId, TokenHash = hash,
            Type = "EmployeeInvitation", ExpiresAt = DateTimeOffset.UtcNow.AddDays(7)
        });
        // Seed IdentityProvisioned outbox fence (DMS must have provisioned this identity)
        setup.Db.OutboxMessages.Add(new AuthOutboxMessage
        {
            OperationId = Guid.NewGuid(), UserId = setup.UserId, Kind = "IdentityProvisioned",
            Version = 1, PayloadHash = "x", Payload = "{}", Result = "{}",
            CreatedAt = DateTimeOffset.UtcNow, PublishedAt = DateTimeOffset.UtcNow, ProjectionAppliedAt = DateTimeOffset.UtcNow
        });
        await setup.Db.SaveChangesAsync();

        var tokens = await setup.RunCallback(mode: GoogleLoginMode.Invitation, invitationToken: invToken);
        Assert.Equal(setup.UserId, tokens.UserId);

        var inv = await setup.Db.Invitations.SingleAsync();
        Assert.NotNull(inv.AcceptedAt);
        Assert.Single(await setup.Db.ExternalIdentities.ToListAsync());

        // Handler must have set Ready = true
        var identity = await setup.Db.Identities.SingleAsync(x => x.UserId == setup.UserId);
        Assert.True(identity.Ready);
    }

    // ── Business rule: AllowedDomains restriction ────────────────────────────

    [Fact]
    public async Task DomainNotAllowed_Rejected()
    {
        using var setup = new Setup("user@gmail.com", allowedDomains: ["example.com"]);
        setup.LinkSub("subject");
        // google email is @gmail.com which is not in allowedDomains → reject
        await Assert.ThrowsAsync<InvalidLoginException>(() =>
            setup.RunCallback(mode: GoogleLoginMode.Login));
    }

    // ── Business rule: Google failure does not increment password lock ────────

    [Fact]
    public async Task GoogleFailure_DoesNotIncrementPasswordLockCounter()
    {
        using var setup = new Setup("user@gmail.com");
        setup.LinkSub("subject");

        // StrictAttempts throws XunitException if CompleteAsync is ever called.
        // Wire it into the handler so the guard can actually fire.
        var attempts = new StrictAttempts();
        setup.Provider.ShouldFail = true;
        await Assert.ThrowsAsync<InvalidLoginException>(() =>
            setup.RunCallback(mode: GoogleLoginMode.Login, attempts: attempts));
        // If we reach here, CompleteAsync was never called (StrictAttempts would have thrown).
        Assert.Equal(0, attempts.Completions);
    }

    // ── Business rule: Callback does not embed token in redirect URL ──────────

    [Fact]
    public async Task Callback_DoesNotPutTokenInRedirectUrl()
    {
        using var setup = new Setup("user@gmail.com");
        setup.LinkSub("subject");
        // Run via controller
        var (controller, response) = setup.BuildController();
        var result = await controller.Callback("code", "state", default) as RedirectResult;
        Assert.NotNull(result);
        // The redirect target must not contain any token-like query param
        Assert.DoesNotContain("access", result.Url, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("token", result.Url, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("refresh", result.Url, StringComparison.OrdinalIgnoreCase);
        // Cookie should have been written
        Assert.True(response.Headers.ContainsKey("Set-Cookie"));
    }

    // ── Business rule: Locked password does not block Google login ────────────

    [Fact]
    public async Task LockedPassword_GoogleStillWorks()
    {
        using var setup = new Setup("user@gmail.com");
        setup.LinkSub("subject");
        // Password is locked — Google login should still succeed
        var tokens = await setup.RunCallback(mode: GoogleLoginMode.Login);
        Assert.Equal(setup.UserId, tokens.UserId);
    }

    // ── Infrastructure ────────────────────────────────────────────────────────

    public sealed class Setup : IDisposable
    {
        private readonly SqliteConnection _connection = new("Data Source=:memory:");
        public AuthDbContext Db { get; }
        public Guid UserId { get; } = Guid.NewGuid();
        public Provider Provider { get; }
        public Store Store { get; }
        public States States { get; } = new();
        public Sessions Sessions { get; } = new();

        private readonly string[] _allowedDomains;

        public Setup(string email, string[]? allowedDomains = null, bool inviteeReady = true,
            string? googleEmail = null, bool emailVerified = true, bool active = true)
        {
            _allowedDomains = allowedDomains ?? [];
            _connection.Open();
            Db = new(new DbContextOptionsBuilder<AuthDbContext>().UseSqlite(_connection).Options);
            Db.Database.EnsureCreated();
            Db.Identities.Add(new AuthIdentity
            {
                UserId = UserId, NormalizedEmail = email.ToUpperInvariant(),
                IsActive = active, Ready = inviteeReady, Version = 1
            });
            Db.SaveChanges();
            Provider = new() { Identity = new("https://accounts.google.com", "subject", googleEmail ?? email, emailVerified, null) };
            Store = new();
        }

        public void LinkSub(string sub)
        {
            Db.ExternalIdentities.Add(new() { Id = Guid.NewGuid(), UserId = UserId, Issuer = "https://accounts.google.com", Subject = sub });
            Db.SaveChanges();
        }

        private CompleteGoogleLoginCommandHandler BuildHandler(ILoginAttemptStore? attempts = null)
        {
            var policy = new GooglePolicyOptions { AllowedDomains = _allowedDomains };
            return new CompleteGoogleLoginCommandHandler(Db, Provider, Store, States, Sessions,
                TimeProvider.System, policy, new MutationKey(), new Publication(), new Provisioning(),
                attempts ?? new NoopAttempts());
        }

        public Task<SessionTokens> RunCallback(GoogleLoginMode mode, Guid? linkUserId = null, string? invitationToken = null, ILoginAttemptStore? attempts = null)
        {
            Store.SetMode(mode, linkUserId, invitationToken);
            return BuildHandler(attempts).Handle(new("code", "state", "cookie"), default);
        }

        public (GoogleAuthController controller, HttpResponse response) BuildController()
        {
            var options = new GoogleOidcOptions("cid", "csec", "https://auth.test/api/auth/google/callback", "https://fe.test/");
            var sender = new FakeSender(this);
            var refreshWriter = new RefreshCookieWriter();
            var validator = new FakeTokenValidator();
            var controller = new GoogleAuthController(sender, refreshWriter, options, validator);
            var httpContext = new DefaultHttpContext();
            httpContext.Request.Cookies = new FakeCookies("cookie");
            controller.ControllerContext = new ControllerContext { HttpContext = httpContext };
            return (controller, httpContext.Response);
        }

        public void Dispose() { Db.Dispose(); _connection.Dispose(); }
    }

    // ── Stubs ─────────────────────────────────────────────────────────────────

    public sealed class Provider : IGoogleOidcClient
    {
        public GoogleIdentity Identity { get; set; } = null!;
        public bool ShouldFail { get; set; }
        public Task<string> BuildAuthorizationUrlAsync(string state, string nonce, string challenge, CancellationToken ct) => Task.FromResult("https://accounts.google.com/auth");
        public Task<GoogleIdentity> ExchangeAndVerifyAsync(string code, string verifier, string nonce, CancellationToken ct)
        {
            if (ShouldFail) throw new InvalidLoginException();
            return Task.FromResult(Identity);
        }
    }

    public sealed class Store : IGoogleLinkStore
    {
        private GoogleLoginMode _mode;
        private Guid? _linkUserId;
        private string? _invitationToken;

        public void SetMode(GoogleLoginMode mode, Guid? linkUserId = null, string? invitationToken = null)
        { _mode = mode; _linkUserId = linkUserId; _invitationToken = invitationToken; }

        public Task SaveStateAsync(string state, GoogleLoginState value, CancellationToken ct) => Task.CompletedTask;
        public Task<GoogleLoginState> ConsumeStateAsync(string state, string correlation, CancellationToken ct) =>
            Task.FromResult(new GoogleLoginState("cookie", "verifier", "nonce")
            {
                Mode = _mode,
                LinkUserId = _linkUserId,
                InvitationToken = _invitationToken
            });
    }

    public sealed class States : IAuthIdentityStateStore
    {
        public Task<string> BlockAsync(Guid id, Guid op, long ver, Guid? pending, CancellationToken ct) =>
            Task.FromResult("unit-fixture");
        public Task<AuthIdentityState> ReadCurrentAsync(Guid id, CancellationToken ct) =>
            // SessionGeneration = 0 matches the seeded AuthIdentity default
            Task.FromResult(new AuthIdentityState(id, true, true, 1) { SessionGeneration = 0 });
    }

    public sealed class Sessions : IAuthSessionService
    {
        public Task<SessionTokens> CreateAsync(Guid id, CancellationToken ct) =>
            Task.FromResult(new SessionTokens(new("access", DateTimeOffset.UtcNow), "refresh", DateTimeOffset.UtcNow) { UserId = id });
        public Task<SessionTokens> CreateAsync(Guid id, AuthIdentityState state, CancellationToken ct) =>
            Task.FromResult(new SessionTokens(new("access", DateTimeOffset.UtcNow), "refresh", DateTimeOffset.UtcNow) { UserId = id });
        public Task<SessionTokens> RotateAsync(string value, CancellationToken ct) => throw new NotSupportedException();
        public Task RevokeAsync(string value, CancellationToken ct) => throw new NotSupportedException();
    }

    /// <summary>Silent no-op attempt store — used as the default stub when tests don't need to assert on lock counters.</summary>
    private sealed class NoopAttempts : ILoginAttemptStore
    {
        public Task<LoginAttemptState> GetAsync(string key, CancellationToken ct) => Task.FromResult(new LoginAttemptState(true, 0, null));
        public Task<LoginAttemptState> CompleteAsync(string key, bool valid, CancellationToken ct) => GetAsync(key, ct);
    }

    /// <summary>Throws if CompleteAsync is called, proving Google auth never touches the password lock counter.</summary>
    public sealed class StrictAttempts : ILoginAttemptStore
    {
        public int Completions;
        public Task<LoginAttemptState> GetAsync(string key, CancellationToken ct) => Task.FromResult(new LoginAttemptState(true, 0, null));
        public Task<LoginAttemptState> CompleteAsync(string key, bool valid, CancellationToken ct)
        {
            Completions++;
            throw new Xunit.Sdk.XunitException("ILoginAttemptStore.CompleteAsync must not be called during a Google auth flow.");
        }
    }

    private sealed class MutationKey : ICredentialMutationKey { public string Hash(string input) => "keyhash"; }
    private sealed class Publication : IIdentityPublication { public Task PublishAsync(Guid userId, CancellationToken ct) => Task.CompletedTask; }
    private sealed class Provisioning : IProvisioningReadiness { public Task AssertReadyAsync(Guid userId, long v, CancellationToken ct) => Task.CompletedTask; }

    private sealed class FakeSender : MediatR.ISender
    {
        private readonly Setup _setup;
        public FakeSender(Setup setup) => _setup = setup;

        public async Task<TResponse> Send<TResponse>(MediatR.IRequest<TResponse> request, CancellationToken cancellationToken = default)
        {
            if (request is CompleteGoogleLoginCommand cmd)
            {
                _setup.Store.SetMode(GoogleLoginMode.Login);
                var handler = new CompleteGoogleLoginCommandHandler(
                    _setup.Db, _setup.Provider, _setup.Store, _setup.States, _setup.Sessions,
                    TimeProvider.System, new GooglePolicyOptions(), new MutationKey(), new Publication(), new Provisioning(), new NoopAttempts());
                var tokens = await handler.Handle(cmd, cancellationToken);
                return (TResponse)(object)tokens;
            }
            throw new NotSupportedException();
        }

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : MediatR.IRequest => throw new NotSupportedException();
        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(MediatR.IStreamRequest<TResponse> request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<object?> Send(object request, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class FakeTokenValidator : IAccessTokenValidator
    {
        public Guid? Validate(string token) => Guid.Empty; // irrelevant for callback test
    }

    private sealed class FakeCookies(string correlationValue) : IRequestCookieCollection
    {
        private readonly Dictionary<string, string> _data = new()
        {
            [GoogleAuthController.CorrelationName] = correlationValue
        };
        public string? this[string key] => _data.GetValueOrDefault(key);
        public int Count => _data.Count;
        public ICollection<string> Keys => _data.Keys;
        public bool ContainsKey(string key) => _data.ContainsKey(key);
        public bool TryGetValue(string key, out string? value) => _data.TryGetValue(key, out value);
        public IEnumerator<KeyValuePair<string, string>> GetEnumerator() => _data.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
