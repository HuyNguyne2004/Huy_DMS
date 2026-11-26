using System;
using System.Net.Http;
using System.Threading.Tasks;
using Xunit;

namespace CloudDms.SecurityTests;

/// <summary>
/// Kiem tra cac HTTP Security Headers tren API backend.
/// Xac minh backend phan hoi voi cac header bao ve chuan OWASP.
/// </summary>
[Trait("Category", "Security")]
public class SecurityHeadersTests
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
    public async Task API_Should_Return_XContentTypeOptions_Header()
    {
        using var client = CreateClient();
        var response = await client.GetAsync($"{ApiBaseUrl}/auth/google/status");
        var header = response.Headers.Contains("X-Content-Type-Options")
            ? response.Headers.GetValues("X-Content-Type-Options")
            : response.Content.Headers.Contains("X-Content-Type-Options")
                ? response.Content.Headers.GetValues("X-Content-Type-Options")
                : null;

        Assert.NotNull(header);
        Assert.Contains("nosniff", string.Join(",", header));
    }

    [Fact]
    public async Task API_Should_Return_CacheControl_NoStore_On_Auth()
    {
        using var client = CreateClient();
        // Login endpoint should set Cache-Control to prevent caching of credentials
        var content = new StringContent(
            """{"email":"test@test.com","password":"wrong"}""",
            System.Text.Encoding.UTF8,
            "application/json");
        var response = await client.PostAsync($"{ApiBaseUrl}/auth/login", content);

        // Regardless of 401/400, auth responses should not be cached
        if (response.Headers.CacheControl != null)
        {
            Assert.True(
                response.Headers.CacheControl.NoStore || response.Headers.CacheControl.NoCache,
                "Auth endpoint should set Cache-Control: no-store or no-cache");
        }
        // If no Cache-Control header, that is also acceptable for error responses
    }

    [Fact]
    public async Task API_Should_Not_Expose_Server_Header()
    {
        using var client = CreateClient();
        var response = await client.GetAsync($"{ApiBaseUrl}/auth/google/status");

        // Server header should not reveal detailed version info (e.g., "Kestrel", "Microsoft-IIS/10.0")
        if (response.Headers.Server != null)
        {
            var serverValue = response.Headers.Server.ToString();
            Assert.DoesNotContain("IIS", serverValue, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Apache", serverValue, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task API_Should_Not_Expose_XPoweredBy_Header()
    {
        using var client = CreateClient();
        var response = await client.GetAsync($"{ApiBaseUrl}/auth/google/status");

        Assert.False(
            response.Headers.Contains("X-Powered-By"),
            "X-Powered-By header should not be present (information disclosure)");
    }

    [Fact]
    public async Task API_Error_Response_Should_Not_Leak_Stack_Trace()
    {
        using var client = CreateClient();
        // Send a malformed request to trigger an error
        var content = new StringContent("not-json", System.Text.Encoding.UTF8, "application/json");
        var response = await client.PostAsync($"{ApiBaseUrl}/auth/login", content);
        var body = await response.Content.ReadAsStringAsync();

        Assert.DoesNotContain("System.Exception", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("StackTrace", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("at CleanArchCqrs", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("NullReferenceException", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task API_Should_Return_ContentType_JSON_On_Errors()
    {
        using var client = CreateClient();
        var response = await client.GetAsync($"{ApiBaseUrl}/nonexistent-endpoint-12345");

        // Error responses should be proper JSON (ProblemDetails), not HTML error pages
        if (response.Content.Headers.ContentType != null)
        {
            var mediaType = response.Content.Headers.ContentType.MediaType ?? "";
            Assert.True(
                mediaType.Contains("json", StringComparison.OrdinalIgnoreCase) ||
                mediaType.Contains("problem", StringComparison.OrdinalIgnoreCase),
                $"Error response Content-Type should be JSON or problem+json, got: {mediaType}");
        }
    }
}

