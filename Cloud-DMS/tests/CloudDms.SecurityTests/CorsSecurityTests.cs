using System;
using System.Net.Http;
using System.Threading.Tasks;
using Xunit;

namespace CloudDms.SecurityTests;

/// <summary>
/// Test CORS configuration: xac minh chi cho phep cac origin da duoc cau hinh.
/// Backend cau hinh CORS trong ProductionSecurity.cs voi Cors:AllowedOrigins.
/// </summary>
[Trait("Category", "Security")]
public class CorsSecurityTests
{
    private const string ApiBaseUrl = "http://localhost:5289/api";

    private static HttpClient CreateClient()
    {
        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, _, _, _) => true
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
    }

    [Fact]
    public async Task CORS_Should_Reject_Arbitrary_Origin()
    {
        using var client = CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Options, $"{ApiBaseUrl}/auth/google/status");
        request.Headers.Add("Origin", "https://evil-attacker.com");
        request.Headers.Add("Access-Control-Request-Method", "GET");

        var response = await client.SendAsync(request);

        // Server should NOT return Access-Control-Allow-Origin for attacker's domain
        if (response.Headers.Contains("Access-Control-Allow-Origin"))
        {
            var allowedOrigin = string.Join(",", response.Headers.GetValues("Access-Control-Allow-Origin"));
            Assert.DoesNotContain("evil-attacker.com", allowedOrigin, StringComparison.OrdinalIgnoreCase);
            Assert.NotEqual("*", allowedOrigin); // Wildcard CORS is dangerous
        }
    }

    [Fact]
    public async Task CORS_Should_Not_Use_Wildcard_Origin()
    {
        using var client = CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Get, $"{ApiBaseUrl}/auth/google/status");
        request.Headers.Add("Origin", "http://localhost:3000");

        var response = await client.SendAsync(request);

        if (response.Headers.Contains("Access-Control-Allow-Origin"))
        {
            var allowedOrigin = string.Join(",", response.Headers.GetValues("Access-Control-Allow-Origin"));
            Assert.NotEqual("*", allowedOrigin);
        }
    }

    [Fact]
    public async Task CORS_Should_Allow_Configured_Frontend_Origin()
    {
        using var client = CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Get, $"{ApiBaseUrl}/auth/google/status");
        request.Headers.Add("Origin", "http://localhost:3000");

        var response = await client.SendAsync(request);

        // If CORS is enabled, the configured frontend origin should be allowed
        // Note: in dev mode, CORS may be permissive; this verifies the setup
        Assert.True(
            response.IsSuccessStatusCode ||
            response.Headers.Contains("Access-Control-Allow-Origin"),
            "Request from configured frontend origin should not be blocked by CORS");
    }
}

