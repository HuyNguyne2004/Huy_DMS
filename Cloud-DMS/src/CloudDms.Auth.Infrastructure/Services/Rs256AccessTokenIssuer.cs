using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CloudDms.Auth.Application.Common.Interfaces;
using CloudDms.Auth.Application.Common.Models;
using Microsoft.IdentityModel.Tokens;

namespace CloudDms.Auth.Infrastructure.Services;

public sealed record AccessTokenOptions(string Issuer, string CredentialSelector, string PrivateKeyPem);

public sealed class Rs256AccessTokenIssuer : IAccessTokenIssuer, IAccessTokenValidator, IDisposable
{
    private readonly RSA _key;
    private readonly AccessTokenOptions _options;
    private readonly object _sync = new();

    public Rs256AccessTokenIssuer(AccessTokenOptions options)
    {
        if (!Uri.TryCreate(options.Issuer, UriKind.Absolute, out var issuer) || issuer.Scheme != "https"
            || string.IsNullOrWhiteSpace(options.CredentialSelector))
            throw new ArgumentException("Access token issuer configuration is invalid.");
        _options = options;
        _key = RSA.Create();
        try
        {
            _key.ImportFromPem(options.PrivateKeyPem);
            if (_key.KeySize < 2048) throw new ArgumentException("RSA key must contain at least 2048 bits.");
            _key.ExportParameters(true);
        }
        catch (Exception error) when (error is CryptographicException or ArgumentException)
        { _key.Dispose(); throw new ArgumentException("A valid RSA private key is required."); }
    }

    public AccessTokenResult Issue(Guid userId, Guid sessionId, DateTimeOffset now)
    {
        if (userId == Guid.Empty || sessionId == Guid.Empty) throw new ArgumentException("Token identity is required.");
        var expires = now.AddMinutes(5);
        var header = Encode(JsonSerializer.SerializeToUtf8Bytes(new { alg = "RS256", typ = "JWT", kid = _options.CredentialSelector }));
        var payload = Encode(JsonSerializer.SerializeToUtf8Bytes(new
        {
            iss = _options.Issuer, aud = "cloud-dms-api", sub = userId.ToString("N"), sid = sessionId.ToString("N"),
            jti = Guid.NewGuid().ToString("N"), iat = now.ToUnixTimeSeconds(), nbf = now.ToUnixTimeSeconds(),
            exp = expires.ToUnixTimeSeconds(), auth_key = _options.CredentialSelector
        }));
        var unsigned = header + "." + payload;
        byte[] signature;
        lock (_sync) signature = _key.SignData(Encoding.ASCII.GetBytes(unsigned), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return new AccessTokenResult(unsigned + "." + Encode(signature), expires);
    }

    public Guid? Validate(string token)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 16384) return null;
        try
        {
            RsaSecurityKey publicKey;
            lock (_sync) publicKey = new RsaSecurityKey(_key.ExportParameters(false));
            var handler = new JwtSecurityTokenHandler { MapInboundClaims = false, MaximumTokenSizeInBytes = 16384 };
            handler.ValidateToken(token, new TokenValidationParameters
            {
                ValidIssuer = _options.Issuer,
                ValidAudience = "cloud-dms-api",
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = true,
                RequireExpirationTime = true,
                RequireSignedTokens = true,
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = publicKey,
                ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
                ClockSkew = TimeSpan.FromSeconds(30)
            }, out var validated);
            var sub = ((JwtSecurityToken)validated).Subject;
            return Guid.TryParse(sub, out var id) ? id : null;
        }
        catch { return null; }
    }

    private static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    public void Dispose() => _key.Dispose();
}
