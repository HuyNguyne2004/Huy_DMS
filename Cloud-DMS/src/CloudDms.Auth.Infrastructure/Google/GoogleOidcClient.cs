using System.IdentityModel.Tokens.Jwt;
using System.Text.Json;
using CloudDms.Auth.Application.Common.Exceptions;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Application.Common.Models;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
namespace CloudDms.Auth.Infrastructure.Google;
public sealed record GoogleOidcOptions(string ClientId, string ClientSecret, string RedirectUri, string FrontendCallback)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(ClientId) || string.IsNullOrWhiteSpace(ClientSecret)
            || !Uri.TryCreate(RedirectUri, UriKind.Absolute, out var callback) || callback.Scheme != "https"
            || !Uri.TryCreate(FrontendCallback, UriKind.Absolute, out var frontend) || frontend.Scheme != "https" || !string.IsNullOrEmpty(frontend.Fragment) || !string.IsNullOrEmpty(frontend.Query)) throw new ArgumentException("Google OIDC HTTPS configuration is required.");
    }
}
public sealed class GoogleOidcClient(HttpClient http, GoogleOidcOptions options, TimeProvider time,
    ILogger<GoogleOidcClient>? logger = null) : IGoogleOidcClient
{
    private const string Issuer = "https://accounts.google.com";
    private readonly SemaphoreSlim gate = new(1);
    private Metadata? cached; private DateTimeOffset expires; private DateTimeOffset lastKeyRefresh = DateTimeOffset.MinValue;
    public async Task<string> BuildAuthorizationUrlAsync(string state, string nonce, string challenge, CancellationToken ct)
    {
        options.Validate(); using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(10));
        Metadata metadata;
        try { metadata = await MetadataAsync(false, timeout.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new SecurityUnavailableException(); }
        var query = new Dictionary<string, string> { ["client_id"] = options.ClientId, ["redirect_uri"] = options.RedirectUri, ["response_type"] = "code", ["scope"] = "openid email", ["state"] = state, ["nonce"] = nonce, ["code_challenge"] = challenge, ["code_challenge_method"] = "S256" };
        return metadata.Authorization + "?" + string.Join("&", query.Select(x => Uri.EscapeDataString(x.Key) + "=" + Uri.EscapeDataString(x.Value)));
    }
    public async Task<GoogleIdentity> ExchangeAndVerifyAsync(string code, string verifier, string nonce, CancellationToken ct)
    {
        options.Validate(); using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(10)); var bounded = timeout.Token;
        try
        {
            var metadata = await MetadataAsync(false, bounded);
            using var request = new HttpRequestMessage(HttpMethod.Post, metadata.Token) { Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["grant_type"] = "authorization_code", ["code"] = code, ["code_verifier"] = verifier, ["client_id"] = options.ClientId, ["client_secret"] = options.ClientSecret, ["redirect_uri"] = options.RedirectUri }) };
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, bounded);
            if (!response.IsSuccessStatusCode)
            {
                // Google tu choi doi code -> 401 authentication_failed, va truoc day ly do bi nuot
                // hoan toan. Chi ghi status va truong "error" cua Google (invalid_client /
                // invalid_grant / redirect_uri_mismatch...). Khong ghi code, verifier, client_secret
                // hay bat ky phan nao khac cua body.
                logger?.LogWarning("Google tu choi doi authorization code: HTTP {Status}, error={Error}.",
                    (int)response.StatusCode, await ReadErrorCodeAsync(response, bounded));
                throw new InvalidLoginException();
            }
            using var payload = JsonDocument.Parse(await ReadBoundedAsync(response, bounded)); var jwt = payload.RootElement.GetProperty("id_token").GetString();
            if (jwt is null || jwt.Length > 16384) throw new InvalidLoginException();
            JwtSecurityToken token;
            try { token = Verify(jwt, metadata); }
            catch (SecurityTokenSignatureKeyNotFoundException) { metadata = await MetadataAsync(true, bounded); token = Verify(jwt, metadata); }
            var claims = token.Payload;
            if (!claims.TryGetValue("nonce", out var receivedNonce) || receivedNonce?.ToString() != nonce || string.IsNullOrWhiteSpace(token.Subject) || token.Subject.Length > 255
                || !claims.TryGetValue("email_verified", out var verified) || !bool.TryParse(verified?.ToString(), out var yes) || !yes
                || !claims.TryGetValue("email", out var email) || email is not string address || address.Length > 320 || address.Count(x => x == '@') != 1
                || (claims.TryGetValue("azp", out var azp) && azp?.ToString() != options.ClientId))
            {
                // Ten truong khong khop la du de chan doan; tuyet doi khong ghi gia tri (email,
                // sub, nonce deu la du lieu danh tinh).
                logger?.LogWarning("id_token cua Google khong qua kiem claim: {Reason}.",
                    !claims.TryGetValue("nonce", out var n2) || n2?.ToString() != nonce ? "nonce lech"
                    : string.IsNullOrWhiteSpace(token.Subject) || token.Subject.Length > 255 ? "sub"
                    : !claims.ContainsKey("email_verified") ? "thieu email_verified"
                    : !claims.ContainsKey("email") ? "thieu email" : "azp lech ClientId");
                throw new InvalidLoginException();
            }
            return new(Issuer, token.Subject, address, true, claims.TryGetValue("hd", out var hd) ? hd?.ToString() : null);
        }
        catch (Exception error) when (error is SecurityTokenException or JsonException or KeyNotFoundException or ArgumentException)
        {
            // SecurityTokenException gop ca chu ky sai, audience sai, VA token het han / chua hieu
            // luc do dong ho lech (ClockSkew 30 giay). Ba nguyen nhan rat khac nhau cho cung mot
            // 401, nen phai ghi lai loai exception va message.
            logger?.LogWarning(error, "Xac minh id_token cua Google that bai ({ErrorType}).", error.GetType().Name);
            throw new InvalidLoginException();
        }
        catch (HttpRequestException) { throw new SecurityUnavailableException(); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new SecurityUnavailableException(); }
    }
    // Doc duy nhat truong "error" trong body loi cua Google. Khong bao gio nem: chan doan khong
    // duoc phep lam doi ngoai le that.
    private static async Task<string> ReadErrorCodeAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var document = JsonDocument.Parse(await ReadBoundedAsync(response, ct));
            return document.RootElement.TryGetProperty("error", out var code) ? code.GetString() ?? "(rong)" : "(khong co)";
        }
        catch { return "(khong doc duoc)"; }
    }

    private JwtSecurityToken Verify(string jwt, Metadata metadata)
    {
        var handler = new JwtSecurityTokenHandler { MapInboundClaims = false, MaximumTokenSizeInBytes = 16384 };
        handler.ValidateToken(jwt, new TokenValidationParameters { ValidIssuers = [Issuer, "accounts.google.com"], ValidAudience = options.ClientId, ValidateIssuer = true, ValidateAudience = true, ValidateLifetime = true, RequireExpirationTime = true, RequireSignedTokens = true, ValidateIssuerSigningKey = true, IssuerSigningKeys = metadata.Keys, ValidAlgorithms = [SecurityAlgorithms.RsaSha256], ClockSkew = TimeSpan.FromSeconds(30) }, out var token);
        return (JwtSecurityToken)token;
    }
    private async Task<Metadata> MetadataAsync(bool refresh, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var now = time.GetUtcNow(); if (!refresh && cached is not null && expires > now) return cached;
            if (refresh && now - lastKeyRefresh < TimeSpan.FromSeconds(60)) throw new InvalidLoginException();
            if (refresh) lastKeyRefresh = now;
            using var discovery = await GetJsonAsync(Issuer + "/.well-known/openid-configuration", ct); var root = discovery.RootElement;
            if (root.GetProperty("issuer").GetString() != Issuer) throw new SecurityUnavailableException();
            var authorization = Endpoint(root, "authorization_endpoint"); var token = Endpoint(root, "token_endpoint"); var jwks = Endpoint(root, "jwks_uri");
            using var keys = await GetJsonAsync(jwks, ct); var signing = new JsonWebKeySet(keys.RootElement.GetRawText()).GetSigningKeys();
            if (signing.Count is 0 or > 20) throw new SecurityUnavailableException();
            cached = new(authorization, token, signing); expires = now.AddMinutes(15); return cached;
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or KeyNotFoundException or ArgumentException) { throw new SecurityUnavailableException(); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new SecurityUnavailableException(); }
        finally { gate.Release(); }
    }
    private static string Endpoint(JsonElement value, string key)
    {
        var endpoint = value.GetProperty(key).GetString();
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme != "https" || !string.IsNullOrEmpty(uri.UserInfo)
            || (uri.Host != "accounts.google.com" && uri.Host != "oauth2.googleapis.com" && uri.Host != "www.googleapis.com")) throw new SecurityUnavailableException();
        return endpoint!;
    }
    private async Task<JsonDocument> GetJsonAsync(string url, CancellationToken ct) { using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct); response.EnsureSuccessStatusCode(); return JsonDocument.Parse(await ReadBoundedAsync(response, ct)); }
    private static async Task<string> ReadBoundedAsync(HttpResponseMessage response, CancellationToken ct)
    {
        const int limit = 65536;
        if (response.Content.Headers.ContentLength > limit) throw new SecurityUnavailableException();
        await using var stream = await response.Content.ReadAsStreamAsync(ct); using var data = new MemoryStream(); var buffer = new byte[8192];
        while (true)
        {
            var count = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, limit + 1 - (int)data.Length)), ct);
            if (count == 0) break;
            data.Write(buffer, 0, count); if (data.Length > limit) throw new SecurityUnavailableException();
        }
        return System.Text.Encoding.UTF8.GetString(data.ToArray());
    }
    private sealed record Metadata(string Authorization, string Token, ICollection<SecurityKey> Keys);
}
