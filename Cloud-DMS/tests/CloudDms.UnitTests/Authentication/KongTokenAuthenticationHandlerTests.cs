using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using CleanArchCqrs.API.Authentication;
using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Moq;

namespace CloudDms.UnitTests.Authentication;

/// <summary>
/// Unit tests for KongTokenAuthenticationHandler.
/// Uses an in-test RSA key and self-signed certificate to exercise the handler
/// without a real Kong gateway.
/// </summary>
public sealed class KongTokenAuthenticationHandlerTests : IDisposable
{
    // -------------------------------------------------------------------------
    // Test infrastructure
    // -------------------------------------------------------------------------

    private static readonly string Issuer = "https://sso.test.local";
    private static readonly string Audience = "dms-api";
    private static readonly Guid UserId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid SessionId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private readonly RSA _rsa;
    private readonly X509Certificate2 _kongCert;
    private readonly string _certPath;
    private readonly string _signingKeyPath;
    private readonly GatewayIdentityOptions _options;
    private readonly GatewayCertificateValidator _validator;

    public KongTokenAuthenticationHandlerTests()
    {
        _rsa = RSA.Create(2048);

        var req = new CertificateRequest("CN=test-kong", _rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid("1.3.6.1.5.5.7.3.2") }, critical: false));
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: false, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: true));

        _kongCert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(365));

        _certPath = Path.Combine(Path.GetTempPath(), $"test-kong-{Guid.NewGuid():N}.cer");
        File.WriteAllBytes(_certPath, _kongCert.Export(X509ContentType.Cert));

        _signingKeyPath = Path.Combine(Path.GetTempPath(), $"test-rsa-{Guid.NewGuid():N}.pem");
        File.WriteAllText(_signingKeyPath, _rsa.ExportSubjectPublicKeyInfoPem());

        var fingerprint = _kongCert.GetCertHashString(HashAlgorithmName.SHA256);

        _options = new GatewayIdentityOptions
        {
            TrustedRootPaths = [_certPath],
            KongCertificateFingerprints = [fingerprint],
            CheckRevocation = false,
            Issuer = Issuer,
            Audience = Audience,
            Algorithm = "RS256",
            SigningKeyPaths = [_signingKeyPath]
        };

        _validator = new GatewayCertificateValidator(Options.Create(_options));
    }

    public void Dispose()
    {
        _validator.Dispose();
        _kongCert.Dispose();
        _rsa.Dispose();
        try { File.Delete(_certPath); } catch { /* cleanup best-effort */ }
        try { File.Delete(_signingKeyPath); } catch { /* cleanup best-effort */ }
    }

    // -------------------------------------------------------------------------
    // Helper: build a valid JWT (no actual RS256 signature — handler doesn't verify signature)
    // -------------------------------------------------------------------------

    private string BuildJwt(
        string alg = "RS256",
        string? issuer = null,
        string? audience = null,
        string? sub = null,
        string? sid = null,
        long? expOffset = 299,
        bool omitSid = false,
        bool sign = false,
        long? nbfOffset = null,
        long? iatOverride = null)
    {
        issuer ??= Issuer;
        audience ??= Audience;
        sub ??= UserId.ToString("D");
        sid ??= SessionId.ToString("D");
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var iat = iatOverride ?? now;

        var headerObj = new { alg, typ = "JWT" };
        object payloadObj;
        if (nbfOffset.HasValue)
        {
            var nbf = now + nbfOffset.Value;
            payloadObj = omitSid
                ? (object)new { iss = issuer, aud = audience, sub, iat, nbf, exp = now + (expOffset ?? 299) }
                : new { iss = issuer, aud = audience, sub, sid, iat, nbf, exp = now + (expOffset ?? 299) };
        }
        else
        {
            payloadObj = omitSid
                ? (object)new { iss = issuer, aud = audience, sub, iat, exp = now + (expOffset ?? 299) }
                : new { iss = issuer, aud = audience, sub, sid, iat, exp = now + (expOffset ?? 299) };
        }

        var header = Base64UrlEncoder.Encode(JsonSerializer.SerializeToUtf8Bytes(headerObj));
        var payload = Base64UrlEncoder.Encode(JsonSerializer.SerializeToUtf8Bytes(payloadObj));

        string sig;
        if (sign)
        {
            var signingInput = Encoding.ASCII.GetBytes($"{header}.{payload}");
            var sigBytes = _rsa.SignData(signingInput, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            sig = Base64UrlEncoder.Encode(sigBytes);
        }
        else
        {
            sig = Base64UrlEncoder.Encode(Encoding.ASCII.GetBytes("fakesig"));
        }

        return $"{header}.{payload}.{sig}";
    }

    // -------------------------------------------------------------------------
    // Helper: build handler + context
    // -------------------------------------------------------------------------

    private (KongTokenAuthenticationHandler handler, DefaultHttpContext context) BuildHandler(
        IAccessSnapshotStore? snapshotStore = null,
        X509Certificate2? clientCert = null,
        string? bearerToken = null,
        bool isHttps = true)
    {
        snapshotStore ??= BuildDefaultSnapshotStore();
        var optionsMonitor = new TestOptionsMonitor<AuthenticationSchemeOptions>(new AuthenticationSchemeOptions());
        var keyCache = new Rs256KeyCache(_options);
        var handler = new KongTokenAuthenticationHandler(
            optionsMonitor,
            NullLoggerFactory.Instance,
            System.Text.Encodings.Web.UrlEncoder.Default,
            _validator,
            Options.Create(_options),
            keyCache,
            snapshotStore);

        var context = new DefaultHttpContext();
        if (isHttps) context.Request.Scheme = "https";
        context.Connection.ClientCertificate = clientCert ?? _kongCert;
        if (bearerToken is not null)
            context.Request.Headers.Authorization = $"Bearer {bearerToken}";

        var scheme = new AuthenticationScheme(
            KongTokenAuthenticationHandler.SchemeName,
            KongTokenAuthenticationHandler.SchemeName,
            typeof(KongTokenAuthenticationHandler));
        handler.InitializeAsync(scheme, context).GetAwaiter().GetResult();

        return (handler, context);
    }

    private static IAccessSnapshotStore BuildDefaultSnapshotStore(
        IReadOnlySet<string>? roles = null,
        IReadOnlySet<string>? permissions = null,
        bool sessionActive = true,
        bool userActive = true,
        bool snapshotsComplete = true)
    {
        roles ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Employee" };
        permissions ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var user = new UserAccessSnapshot(UserId, Guid.NewGuid(), null, userActive, 1, roles, permissions);
        var session = new SessionAccessSnapshot(SessionId, UserId, sessionActive, DateTimeOffset.UtcNow.AddHours(1), 1, true);
        var identity = new IdentityAccessSnapshot(Active: true, Ready: true, Version: 1);
        var scope = new ScopeAccessSnapshot("global", 1, false, true);

        var input = new AccessEvaluationInput(
            user,
            session,
            null,
            Array.Empty<ShareGrant>(),
            new[] { scope },
            snapshotsComplete,
            DateTimeOffset.UtcNow,
            "gen1",
            new AuthorizationTarget("none", null))
        {
            Identity = identity
        };

        var mock = new Mock<IAccessSnapshotStore>();
        mock.Setup(s => s.ReadAsync(It.IsAny<ActorIdentity>(), It.IsAny<AuthorizationTarget>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(input);
        return mock.Object;
    }

    // -------------------------------------------------------------------------
    // Tests
    // -------------------------------------------------------------------------

    [Fact]
    public async Task NoClientCertificate_Fails()
    {
        var (handler, _) = BuildHandler(clientCert: null);
        // Need to set null cert — replace
        var context = new DefaultHttpContext();
        context.Request.Scheme = "https";
        context.Connection.ClientCertificate = null;
        context.Request.Headers.Authorization = $"Bearer {BuildJwt()}";
        var scheme = new AuthenticationScheme(
            KongTokenAuthenticationHandler.SchemeName,
            KongTokenAuthenticationHandler.SchemeName,
            typeof(KongTokenAuthenticationHandler));
        await handler.InitializeAsync(scheme, context);

        var result = await handler.AuthenticateAsync();
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task UntrustedClientCertificate_Fails()
    {
        // Create a different cert not in the trusted fingerprints
        using var rsa2 = RSA.Create(2048);
        var req = new CertificateRequest("CN=untrusted", rsa2, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid("1.3.6.1.5.5.7.3.2") }, critical: false));
        using var untrustedCert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(365));

        var (handler, _) = BuildHandler(clientCert: untrustedCert, bearerToken: BuildJwt());
        var result = await handler.AuthenticateAsync();
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task WrongAlgorithm_Fails()
    {
        var token = BuildJwt(alg: "HS256");
        var (handler, _) = BuildHandler(bearerToken: token);
        var result = await handler.AuthenticateAsync();
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task WrongIssuer_Fails()
    {
        var token = BuildJwt(issuer: "https://evil.example.com");
        var (handler, _) = BuildHandler(bearerToken: token);
        var result = await handler.AuthenticateAsync();
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task WrongAudience_Fails()
    {
        var token = BuildJwt(audience: "other-service");
        var (handler, _) = BuildHandler(bearerToken: token);
        var result = await handler.AuthenticateAsync();
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task MissingSid_Fails()
    {
        var token = BuildJwt(omitSid: true);
        var (handler, _) = BuildHandler(bearerToken: token);
        var result = await handler.AuthenticateAsync();
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task InvalidSignature_Fails()
    {
        // Token with correct claims but unsigned (fake sig) must be rejected
        var token = BuildJwt(sign: false);
        var (handler, _) = BuildHandler(bearerToken: token);
        var result = await handler.AuthenticateAsync();
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task Expired_Fails()
    {
        var token = BuildJwt(expOffset: -1);
        var (handler, _) = BuildHandler(bearerToken: token);
        var result = await handler.AuthenticateAsync();
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task ValidToken_SetsSnapshotAndRoleClaimsFromRedis()
    {
        var roles = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Employee", "TenantAdmin" };
        var permissions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "quota.allocate" };
        var store = BuildDefaultSnapshotStore(roles: roles, permissions: permissions);

        var token = BuildJwt(sign: true);
        var (handler, context) = BuildHandler(snapshotStore: store, bearerToken: token);

        var result = await handler.AuthenticateAsync();

        Assert.True(result.Succeeded);

        // Snapshot stored
        Assert.NotNull(context.Items[KongTokenAuthenticationHandler.SnapshotItem]);

        // Both roles present in principal
        var principal = result.Principal!;
        var roleClaims = principal.FindAll(ClaimTypes.Role).Select(c => c.Value).ToHashSet();
        Assert.Contains("Employee", roleClaims);
        Assert.Contains("TenantAdmin", roleClaims);

        // Permission claim present
        var permClaims = principal.FindAll("permission").Select(c => c.Value).ToHashSet();
        Assert.Contains("quota.allocate", permClaims);
    }

    [Fact]
    public async Task BlockedSession_FailsWith401()
    {
        // Session with IsActive = false simulates a blocked/revoked session
        var store = BuildDefaultSnapshotStore(sessionActive: false);
        var token = BuildJwt(sign: true);
        var (handler, _) = BuildHandler(snapshotStore: store, bearerToken: token);

        var result = await handler.AuthenticateAsync();
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task ValidToken_NeverGrantsSystemAdminBeyondSnapshot()
    {
        var store = BuildDefaultSnapshotStore(roles: new HashSet<string> { "Employee" }, permissions: new HashSet<string> { "file.download" });
        var (handler, _) = BuildHandler(snapshotStore: store, bearerToken: BuildToken());
        var result = await handler.AuthenticateAsync();
        result.Succeeded.Should().BeTrue();
        result.Principal!.FindAll(ClaimTypes.Role).Select(c => c.Value).Should().BeEquivalentTo(["Employee"]);
        result.Principal!.FindAll("permission").Select(c => c.Value).Should().BeEquivalentTo(["file.download"]);
    }

    [Fact]
    public async Task NotBeforeInFuture_Fails()
    {
        // nbf = now + 120 vượt quá clock-skew 30 giây → token chưa có hiệu lực
        var token = BuildJwt(sign: true, nbfOffset: 120);
        var (handler, _) = BuildHandler(bearerToken: token);
        var result = await handler.AuthenticateAsync();
        result.Succeeded.Should().BeFalse();
    }

    [Fact]
    public async Task IssuedAtInFuture_Fails()
    {
        // iat = now + 120 vượt quá clock-skew 30 giây → token không hợp lệ
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var token = BuildJwt(sign: true, iatOverride: now + 120);
        var (handler, _) = BuildHandler(bearerToken: token);
        var result = await handler.AuthenticateAsync();
        result.Succeeded.Should().BeFalse();
    }

    [Fact]
    public async Task DuplicateClaimName_Fails()
    {
        // Payload JSON thủ công chứa hai khoá "sub" trùng nhau
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var headerObj = new { alg = "RS256", typ = "JWT" };
        var headerEncoded = Base64UrlEncoder.Encode(JsonSerializer.SerializeToUtf8Bytes(headerObj));
        // Viết tay JSON để có hai khoá "sub": GUID hợp lệ trước, chuỗi không hợp lệ sau.
        // Thứ tự này đảm bảo kiểm tra trùng khoá tại handler line 71-72 phải kích hoạt
        // (không phụ thuộc vào việc parser chọn giá trị cuối hay đầu).
        var payloadJson = $@"{{""iss"":""{Issuer}"",""aud"":""{Audience}"",""sub"":""{UserId:D}"",""sub"":""not-a-guid"",""sid"":""{SessionId:D}"",""iat"":{now},""exp"":{now + 299}}}";
        var payloadEncoded = Base64UrlEncoder.Encode(Encoding.UTF8.GetBytes(payloadJson));
        var signingInput = Encoding.ASCII.GetBytes($"{headerEncoded}.{payloadEncoded}");
        var sigBytes = _rsa.SignData(signingInput, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var token = $"{headerEncoded}.{payloadEncoded}.{Base64UrlEncoder.Encode(sigBytes)}";

        var (handler, _) = BuildHandler(bearerToken: token);
        var result = await handler.AuthenticateAsync();
        result.Succeeded.Should().BeFalse();
    }

    [Fact]
    public async Task SubjectNotGuid_Fails()
    {
        // sub là chuỗi tuỳ ý, không phải GUID hợp lệ
        var token = BuildJwt(sign: true, sub: "admin");
        var (handler, _) = BuildHandler(bearerToken: token);
        var result = await handler.AuthenticateAsync();
        result.Succeeded.Should().BeFalse();
    }

    [Fact]
    public async Task OversizedAuthorizationHeader_Fails()
    {
        // Authorization header = "Bearer " (7 ký tự) + 16 393 ký tự 'a' = 16 400 tổng
        // Vượt giới hạn 16 384 ký tự → handler từ chối vì kích thước, không phải scheme sai
        var oversized = "Bearer " + new string('a', 16393);
        var (handler, context) = BuildHandler();
        context.Request.Headers.Authorization = oversized;
        var result = await handler.AuthenticateAsync();
        result.Succeeded.Should().BeFalse();
    }

    // Helper alias matching test brief
    private string BuildToken() => BuildJwt(sign: true);

    // -------------------------------------------------------------------------
    // Helper: simple IOptionsMonitor implementation
    // -------------------------------------------------------------------------

    private sealed class TestOptionsMonitor<T>(T value) : IOptionsMonitor<T>
    {
        public T CurrentValue => value;
        public T Get(string? name) => value;
        public IDisposable? OnChange(Action<T, string?> listener) => null;
    }
}
