using System;
using System.Collections.Generic;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Threading.Tasks;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace CloudDms.SecurityTests;

/// <summary>
/// Test bao mat JWT Token: token gia mao, het han, sai signature, alg:none attack.
/// </summary>
[Trait("Category", "Security")]
public class JwtSecurityTests
{
    private const string ApiBaseUrl = "http://localhost:5289/api";
    private const string ValidSecret = "52fca37e9aef90dd6b9dbe1e1dfc4023855c44e2702c738cfca35d468f87845f";
    private const string WrongSecret = "0000000000000000000000000000000000000000000000000000000000000000";

    private static HttpClient CreateClient()
    {
        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, _, _, _) => true
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
    }

    private static string GenerateToken(string secret, DateTime? expires = null, string? role = null, string? alg = null)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret));
        var credentials = new SigningCredentials(key, alg ?? SecurityAlgorithms.HmacSha256);

        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, Guid.NewGuid().ToString()),
            new(ClaimTypes.Email, "test@clouddms.com"),
            new(ClaimTypes.Role, role ?? "SystemAdmin"),
            new("userId", Guid.NewGuid().ToString())
        };

        var expiryTime = expires ?? DateTime.UtcNow.AddHours(1);
        var tokenDescriptor = new SecurityTokenDescriptor
        {
            Subject = new ClaimsIdentity(claims),
            NotBefore = expiryTime < DateTime.UtcNow ? expiryTime.AddHours(-1) : DateTime.UtcNow,
            Expires = expiryTime,
            Issuer = "CleanArchCqrs",
            Audience = "CleanArchCqrs.Client",
            SigningCredentials = credentials
        };

        var handler = new JwtSecurityTokenHandler();
        var token = handler.CreateToken(tokenDescriptor);
        return handler.WriteToken(token);
    }

    [Fact]
    public async Task Expired_Token_Should_Be_Rejected()
    {
        var expiredToken = GenerateToken(ValidSecret, expires: DateTime.UtcNow.AddMinutes(-30));

        using var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", expiredToken);

        var response = await client.GetAsync($"{ApiBaseUrl}/drive");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Token_With_Wrong_Signature_Should_Be_Rejected()
    {
        var tamperedToken = GenerateToken(WrongSecret);

        using var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tamperedToken);

        var response = await client.GetAsync($"{ApiBaseUrl}/drive");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Token_With_Tampered_Claims_Should_Be_Rejected()
    {
        // Generate a valid token, then tamper with the payload
        var validToken = GenerateToken(ValidSecret);
        var parts = validToken.Split('.');
        Assert.Equal(3, parts.Length);

        // Decode payload, modify role to SystemAdmin, re-encode (signature will mismatch)
        var payloadJson = Encoding.UTF8.GetString(Base64UrlDecode(parts[1]));
        payloadJson = payloadJson.Replace("SystemAdmin", "Hacker");
        parts[1] = Base64UrlEncode(Encoding.UTF8.GetBytes(payloadJson));

        var tamperedToken = string.Join(".", parts);

        using var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tamperedToken);

        var response = await client.GetAsync($"{ApiBaseUrl}/drive");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task AlgNone_Attack_Token_Should_Be_Rejected()
    {
        // Craft a token with alg:none (classic JWT attack)
        var header = Base64UrlEncode(Encoding.UTF8.GetBytes("""{"alg":"none","typ":"JWT"}"""));
        var payload = Base64UrlEncode(Encoding.UTF8.GetBytes($$"""
        {
            "sub":"{{Guid.NewGuid()}}",
            "email":"hacker@evil.com",
            "role":"SystemAdmin",
            "exp":{{DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds()}},
            "iss":"CleanArchCqrs",
            "aud":"CleanArchCqrs.Client"
        }
        """));

        var noneToken = $"{header}.{payload}.";

        using var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", noneToken);

        var response = await client.GetAsync($"{ApiBaseUrl}/drive");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Random_Garbage_Token_Should_Be_Rejected()
    {
        using var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "this.is.not.a.jwt.token");

        var response = await client.GetAsync($"{ApiBaseUrl}/drive");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task No_Token_Should_Return_Unauthorized()
    {
        using var client = CreateClient();

        var response = await client.GetAsync($"{ApiBaseUrl}/drive");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private static byte[] Base64UrlDecode(string input)
    {
        var padded = input.Replace('-', '+').Replace('_', '/');
        switch (padded.Length % 4)
        {
            case 2: padded += "=="; break;
            case 3: padded += "="; break;
        }
        return Convert.FromBase64String(padded);
    }

    private static string Base64UrlEncode(byte[] input)
    {
        return Convert.ToBase64String(input)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
    }
}

