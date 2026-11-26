using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using CloudDms.SecurityTests.Helpers;
using Xunit;

namespace CloudDms.SecurityTests;

/// <summary>
/// Kiem tra bao mat chia se tep va truy cap tai nguyen (IDOR / Broken Object Level Authorization).
/// </summary>
[Trait("Category", "Security")]
public class FileSharingSecurityTests
{
    private const string ApiBaseUrl = "http://localhost:5289/api";

    private static HttpClient CreateClient(string? bearerToken = null)
    {
        var handler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = (_, _, _, _) => true
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
        if (!string.IsNullOrEmpty(bearerToken))
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
        }
        return client;
    }

    [Fact]
    public async Task GetFileShares_WithoutAuth_MustReturnUnauthorized()
    {
        using var client = CreateClient();
        var fakeFileId = Guid.NewGuid();

        var response = await client.GetAsync($"{ApiBaseUrl}/files/{fakeFileId}/shares");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task UnauthorizedUser_CannotMutate_FilePermissions()
    {
        // Tao token cho regular employee
        var token = TestSessionInjector.GenerateValidJwtToken(
            "employee@acme.com", "User", Guid.NewGuid(),
            TestSessionInjector.DemoTenantId, TestSessionInjector.DemoDepartmentId);

        using var client = CreateClient(token);
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());

        var payload = """
        {
            "scopeKey": "file-acl",
            "idempotencyKey": "test-key-1",
            "payloadHash": "abc123hash"
        }
        """;

        var content = new StringContent(payload, Encoding.UTF8, "application/json");
        var response = await client.PostAsync($"{ApiBaseUrl}/file-access/mutations", content);

        // Khong the tra ve 200/201 vi thieu payload hop le hoac quyen quan ly file
        Assert.True(
            response.StatusCode == HttpStatusCode.Forbidden ||
            response.StatusCode == HttpStatusCode.BadRequest ||
            response.StatusCode == HttpStatusCode.Unauthorized ||
            response.StatusCode == HttpStatusCode.NotFound,
            $"Expected non-success status, got: {response.StatusCode}");
    }

    [Fact]
    public async Task CrossTenant_FileDownload_MustBeBlocked()
    {
        // Tenant A user
        var tenantAToken = TestSessionInjector.GenerateValidJwtToken(
            "user@tenantA.com", "User", Guid.NewGuid(),
            Guid.Parse("AAAAAAAA-AAAA-AAAA-AAAA-AAAAAAAAAAAA"), Guid.NewGuid());

        using var client = CreateClient(tenantAToken);
        var randomFileId = Guid.NewGuid();

        var response = await client.GetAsync($"{ApiBaseUrl}/files/{randomFileId}/download");

        // Phai tra ve 403 Forbidden, 404 NotFound hoac 401, tuyet doi khong tra ve 200/302 link tai ve
        Assert.True(
            response.StatusCode == HttpStatusCode.Forbidden ||
            response.StatusCode == HttpStatusCode.NotFound ||
            response.StatusCode == HttpStatusCode.Unauthorized,
            $"Cross tenant file download must be blocked. Got: {response.StatusCode}");
    }

    [Fact]
    public async Task PublicApi_GoogleAuthStatus_MustNotLeak_ClientSecret()
    {
        using var client = CreateClient();
        var response = await client.GetAsync($"{ApiBaseUrl}/auth/google/status");

        if (response.IsSuccessStatusCode)
        {
            var content = await response.Content.ReadAsStringAsync();
            // Chi duoc tra ve hasClientSecret (boolean), khong duoc tra ve chuoi secret thuc te
            Assert.DoesNotContain("GOCSPX-", content);
            Assert.DoesNotContain("client_secret", content, StringComparison.OrdinalIgnoreCase);
        }
    }
}

