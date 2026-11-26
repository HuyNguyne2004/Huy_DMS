using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using Xunit;

namespace CloudDms.SecurityTests;

/// <summary>
/// Test Rate Limiting: kiem tra brute-force protection tren endpoint auth.
/// Backend su dung [EnableRateLimiting("auth")] tren AuthController.
/// </summary>
[Trait("Category", "Security")]
public class RateLimitingTests
{
    private const string ApiBaseUrl = "http://localhost:5289/api";
    private const int BruteForceAttempts = 30; // Gui lien tuc nhieu request

    private static HttpClient CreateClient()
    {
        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, _, _, _) => true
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
    }

    [Fact]
    public async Task Login_BruteForce_Should_Be_RateLimited()
    {
        using var client = CreateClient();

        var loginPayload = """{"email":"attacker@evil.com","password":"WrongPassword123!"}""";
        var content = new StringContent(loginPayload, Encoding.UTF8, "application/json");

        bool rateLimited = false;

        for (int i = 0; i < BruteForceAttempts; i++)
        {
            var response = await client.PostAsync(
                $"{ApiBaseUrl}/auth/login",
                new StringContent(loginPayload, Encoding.UTF8, "application/json"));

            if (response.StatusCode == HttpStatusCode.TooManyRequests ||
                (int)response.StatusCode == 429)
            {
                rateLimited = true;
                break;
            }
        }

        Assert.True(rateLimited,
            $"After {BruteForceAttempts} rapid login attempts, server should return 429 Too Many Requests. " +
            "Rate limiting may not be configured on the auth endpoint.");
    }

    [Fact]
    public async Task Rapid_API_Calls_Without_Auth_Should_Not_Crash_Server()
    {
        using var client = CreateClient();

        // Gui nhieu request nhanh den protected endpoint khong co token
        var tasks = new Task<HttpResponseMessage>[20];
        for (int i = 0; i < 20; i++)
        {
            tasks[i] = client.GetAsync($"{ApiBaseUrl}/drive");
        }

        var responses = await Task.WhenAll(tasks);

        // Tat ca phai tra ve 401, khong duoc 500
        foreach (var response in responses)
        {
            Assert.NotEqual(HttpStatusCode.InternalServerError, response.StatusCode);
        }
    }
}

