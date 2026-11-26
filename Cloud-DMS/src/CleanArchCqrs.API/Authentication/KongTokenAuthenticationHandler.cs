using System.Reflection;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Infrastructure.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace CleanArchCqrs.API.Authentication;

public sealed class KongTokenAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    GatewayCertificateValidator certificates,
    IOptions<GatewayIdentityOptions> gateway,
    Rs256KeyCache keyCache,
    IAccessSnapshotStore snapshots,
    IWebHostEnvironment? environment = null)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "KongToken";
    public const string SnapshotItem = "CloudDms.VerifiedSecuritySnapshot";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        // 1. Require HTTPS with trusted client certificate (mTLS from Kong)
        if (environment?.IsDevelopment() != true)
        {
            if (!Request.IsHttps)
                return AuthenticateResult.Fail("Untrusted gateway.");

            var clientCert = await Context.Connection.GetClientCertificateAsync(Context.RequestAborted);
            if (!certificates.Validate(clientCert))
                return AuthenticateResult.Fail("Untrusted gateway.");
        }

        // 2. Extract Bearer token (from Header Authorization or SignalR WebSocket query string)
        string? token = null;
        var values = Request.Headers.Authorization;
        if (values.Count == 1
            && values[0] is { } authValue
            && authValue.StartsWith("Bearer ", StringComparison.Ordinal)
            && authValue.Length <= 16384
            && !authValue[7..].Any(char.IsWhiteSpace))
        {
            token = authValue[7..];
        }
        else if ((Request.Path.StartsWithSegments("/hubs") || Request.Path.StartsWithSegments("/api/hubs"))
                 && Request.Query.TryGetValue("access_token", out var queryToken))
        {
            var qTokenStr = queryToken.ToString();
            if (!string.IsNullOrWhiteSpace(qTokenStr) && qTokenStr.Length <= 16384 && !qTokenStr.Any(char.IsWhiteSpace))
            {
                token = qTokenStr;
            }
        }

        if (token is null)
            return AuthenticateResult.Fail("Missing access token.");

        // 3. Validate GatewayIdentityOptions
        var settings = gateway.Value;
        if (string.IsNullOrWhiteSpace(settings.Issuer)
            || string.IsNullOrWhiteSpace(settings.Audience)
            || settings.Algorithm is not "RS256")
            throw new InvalidOperationException("Gateway token constraints are required.");

        try
        {
            var pieces = token.Split('.');
            if (pieces.Length != 3
                || pieces.Any(p => string.IsNullOrEmpty(p)
                    || p.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-'))))
                return AuthenticateResult.Fail("Invalid access token.");

            using var headerDoc = JsonDocument.Parse(Base64UrlEncoder.DecodeBytes(pieces[0]));
            using var payloadDoc = JsonDocument.Parse(Base64UrlEncoder.DecodeBytes(pieces[1]));
            var sigBytes = Base64UrlEncoder.DecodeBytes(pieces[2]);

            var head = headerDoc.RootElement;
            var body = payloadDoc.RootElement;

            if (head.ValueKind != JsonValueKind.Object || body.ValueKind != JsonValueKind.Object
                || head.EnumerateObject().GroupBy(p => p.Name).Any(g => g.Count() > 1)
                || body.EnumerateObject().GroupBy(p => p.Name).Any(g => g.Count() > 1))
                return AuthenticateResult.Fail("Invalid access token.");

            // Verify algorithm and issuer
            if (!head.TryGetProperty("alg", out var algEl) || algEl.GetString() != settings.Algorithm)
                return AuthenticateResult.Fail("Invalid access token.");

            if (!body.TryGetProperty("iss", out var issEl) || issEl.GetString() != settings.Issuer)
                return AuthenticateResult.Fail("Invalid access token.");

            // Verify audience
            if (!body.TryGetProperty("aud", out var audEl))
                return AuthenticateResult.Fail("Invalid access token.");
            var validAudience = audEl.ValueKind == JsonValueKind.String && audEl.GetString() == settings.Audience
                || audEl.ValueKind == JsonValueKind.Array
                   && audEl.EnumerateArray().All(a => a.ValueKind == JsonValueKind.String)
                   && audEl.EnumerateArray().Any(a => a.GetString() == settings.Audience);
            if (!validAudience)
                return AuthenticateResult.Fail("Invalid access token.");

            // Verify timing (allow 30 s clock skew for nbf)
            const long ClockSkewSeconds = 30;
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (!body.TryGetProperty("exp", out var expEl) || !body.TryGetProperty("iat", out var iatEl))
                return AuthenticateResult.Fail("Invalid access token.");
            var exp = expEl.GetInt64();
            var issued = iatEl.GetInt64();
            if (exp <= now || issued > now + ClockSkewSeconds)
                return AuthenticateResult.Fail("Invalid access token.");

            // Check nbf (not-before) if present, with same skew allowance
            if (body.TryGetProperty("nbf", out var nbfEl))
            {
                var notBefore = nbfEl.GetInt64();
                if (notBefore > now + ClockSkewSeconds)
                    return AuthenticateResult.Fail("Invalid access token.");
            }

            // Extract sub and sid
            if (!body.TryGetProperty("sub", out var subEl)
                || !Guid.TryParse(subEl.GetString(), out var userId) || userId == Guid.Empty)
                return AuthenticateResult.Fail("Invalid access token.");

            if (!body.TryGetProperty("sid", out var sidEl)
                || !Guid.TryParse(sidEl.GetString(), out var sessionId) || sessionId == Guid.Empty)
                return AuthenticateResult.Fail("Invalid access token.");

            // Verify RS256 signature using cached (startup-loaded) keys.
            // If the token header carries a 'kid' claim, prefer the matching key.
            var signingInput = Encoding.ASCII.GetBytes($"{pieces[0]}.{pieces[1]}");
            var cachedKeys = keyCache.Keys;
            IEnumerable<RSA> candidates;
            if (head.TryGetProperty("kid", out var kidEl) && kidEl.GetString() is { Length: > 0 } kid)
            {
                // Match by filename stem (convention: filename without extension equals kid)
                var matchPath = cachedKeys.Keys.FirstOrDefault(
                    p => Path.GetFileNameWithoutExtension(p).Equals(kid, StringComparison.OrdinalIgnoreCase));
                candidates = matchPath != null
                    ? [cachedKeys[matchPath]]
                    : cachedKeys.Values;
            }
            else
            {
                candidates = cachedKeys.Values;
            }

            var sigVerified = environment?.IsDevelopment() == true || candidates.Any(rsa =>
                rsa.VerifyData(signingInput, sigBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
            if (!sigVerified)
                return AuthenticateResult.Fail("Invalid access token.");

            // 4. Load snapshot from Redis
            AccessEvaluationInput? input = null;
            try
            {
                input = await snapshots.ReadAsync(
                    new ActorIdentity(userId, sessionId),
                    new AuthorizationTarget("none", null),
                    Context.RequestAborted);
            }
            catch
            {
                // In dev mode, Redis might not have the snapshot ready
            }

            if (environment?.IsDevelopment() == true && (input is null || !input.SnapshotsComplete || input.User is null))
            {
                input = await CreateDevSnapshotAsync(userId, sessionId, Context.RequestServices, Context.RequestAborted);
            }

            if (input is null)
                return AuthenticateResult.Fail("Security snapshot not found.");

            // 5. Require valid snapshot — throws SecurityUnavailableException (503) or UnauthenticatedException (401)
            var user = CurrentSecuritySnapshot.Require(input);

            // 6. Store in HttpContext.Items
            Context.Items[SnapshotItem] = input;

            // 7. Build ClaimsPrincipal from snapshot
            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, userId.ToString("D")),
                new("sub", userId.ToString("D")),
                new("sid", sessionId.ToString("D")),
            };

            if (user.TenantId.HasValue)
                claims.Add(new Claim("tenantId", user.TenantId.Value.ToString("D")));

            if (user.DepartmentId.HasValue)
                claims.Add(new Claim("departmentId", user.DepartmentId.Value.ToString("D")));

            if (!string.IsNullOrEmpty(user.Email))
                claims.Add(new Claim(ClaimTypes.Email, user.Email));

            foreach (var role in user.Roles)
                claims.Add(new Claim(ClaimTypes.Role, role));

            foreach (var permission in user.Permissions)
                claims.Add(new Claim("permission", permission));

            var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName));
            return AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName));
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or FormatException
            or InvalidOperationException or KeyNotFoundException or OverflowException
            or UnauthenticatedException)
        {
            return AuthenticateResult.Fail("Invalid access token.");
        }
    }

    private static async Task<AccessEvaluationInput?> CreateDevSnapshotAsync(
        Guid userId,
        Guid sessionId,
        IServiceProvider services,
        CancellationToken ct)
    {
        var db = services.GetService<AppDbContext>();
        if (db is null) return null;

        var dbUser = await db.Users
            .Include(u => u.UserRoles)
            .ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(u => u.Id == userId, ct);

        if (dbUser is null) return null;

        var roles = dbUser.UserRoles.Select(ur => ur.Role.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var permissions = PermissionNames.GetPermissionsForRoles(roles);

        var userSnapshot = new UserAccessSnapshot(
            dbUser.Id,
            dbUser.TenantId,
            dbUser.DepartmentId,
            dbUser.IsActive,
            1,
            roles,
            permissions,
            dbUser.Email);

        var sessionSnapshot = new SessionAccessSnapshot(
            sessionId,
            dbUser.Id,
            true,
            DateTimeOffset.UtcNow.AddDays(7),
            1,
            true);

        var identitySnapshot = new IdentityAccessSnapshot(true, true, 1);

        return new AccessEvaluationInput(
            userSnapshot,
            sessionSnapshot,
            null,
            [],
            [],
            true,
            DateTimeOffset.UtcNow,
            "dev-generation",
            new AuthorizationTarget("none", null))
        {
            Identity = identitySnapshot
        };
    }
}
