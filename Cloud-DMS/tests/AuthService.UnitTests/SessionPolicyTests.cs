using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CloudDms.Auth.Infrastructure.Services;
using Xunit;

namespace AuthService.UnitTests;

public sealed class SessionPolicyTests
{
    [Fact]
    public void TokenLifetimeIsFiveMinutes()
    {
        using var rsa = RSA.Create(2048);
        using var issuer = new Rs256AccessTokenIssuer(new AccessTokenOptions("https://auth.example.test", "credential-2026", rsa.ExportPkcs8PrivateKeyPem()));
        var now = new DateTimeOffset(2026, 10, 8, 0, 0, 0, TimeSpan.Zero);
        var user = Guid.NewGuid(); var session = Guid.NewGuid();
        var access = issuer.Issue(user, session, now);
        Assert.Equal(TimeSpan.FromMinutes(5), access.ExpiresAt - now);
        var parts = access.AccessToken.Split('.');
        Assert.Equal(3, parts.Length);
        Assert.True(rsa.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), Decode(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        using var header = JsonDocument.Parse(Decode(parts[0]));
        using var body = JsonDocument.Parse(Decode(parts[1]));
        Assert.Equal("RS256", header.RootElement.GetProperty("alg").GetString());
        Assert.Equal("credential-2026", body.RootElement.GetProperty("auth_key").GetString());
        Assert.Equal("https://auth.example.test", body.RootElement.GetProperty("iss").GetString());
        Assert.Equal("cloud-dms-api", body.RootElement.GetProperty("aud").GetString());
        Assert.Equal(user.ToString("N"), body.RootElement.GetProperty("sub").GetString());
        Assert.Equal(session.ToString("N"), body.RootElement.GetProperty("sid").GetString());
        Assert.Equal(now.ToUnixTimeSeconds(), body.RootElement.GetProperty("iat").GetInt64());
        Assert.Equal(now.ToUnixTimeSeconds(), body.RootElement.GetProperty("nbf").GetInt64());
        Assert.Equal(now.AddMinutes(5).ToUnixTimeSeconds(), body.RootElement.GetProperty("exp").GetInt64());
        Assert.True(Guid.TryParse(body.RootElement.GetProperty("jti").GetString(), out _));
        Assert.False(body.RootElement.TryGetProperty("role", out _));
        Assert.False(body.RootElement.TryGetProperty("permission", out _));
    }

    [Fact]
    public void PublicKeyCannotBeUsedAsSigningKey()
    {
        using var rsa = RSA.Create(2048);
        Assert.Throws<ArgumentException>(() => new Rs256AccessTokenIssuer(new AccessTokenOptions("https://auth.example.test", "key", rsa.ExportSubjectPublicKeyInfoPem())));
    }

    private static byte[] Decode(string value) => Convert.FromBase64String(value.Replace('-', '+').Replace('_', '/') + new string('=', (4 - value.Length % 4) % 4));
}
