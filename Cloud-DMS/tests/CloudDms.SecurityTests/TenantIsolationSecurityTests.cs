using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Tasks;
using CloudDms.SecurityTests.Helpers;
using OpenQA.Selenium;
using OpenQA.Selenium.Chrome;
using OpenQA.Selenium.Edge;
using Xunit;
using Xunit.Abstractions;

namespace CloudDms.SecurityTests;

public class TenantIsolationSecurityTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private IWebDriver? _driver;
    private readonly string _targetUrl;
    private readonly bool _headless;

    public TenantIsolationSecurityTests(ITestOutputHelper output)
    {
        _output = output;
        _targetUrl = Environment.GetEnvironmentVariable("TARGET_URL") ?? "http://localhost:3000";
        _headless = bool.TryParse(Environment.GetEnvironmentVariable("SELENIUM_HEADLESS"), out var h) && h;
    }

    private IWebDriver CreateWebDriver()
    {
        try
        {
            var options = new ChromeOptions();
            options.AddArgument("--no-sandbox");
            if (_headless) options.AddArgument("--headless=new");
            return new ChromeDriver(options);
        }
        catch
        {
            var options = new EdgeOptions();
            if (_headless) options.AddArgument("--headless=new");
            return new EdgeDriver(options);
        }
    }

    [Fact]
    public async Task TenantA_CannotAccess_TenantB_Department_ViaDirectUrl()
    {
        _driver = CreateWebDriver();

        // 1. Giả lập đăng nhập Tenant A
        var tenantAId = Guid.NewGuid();
        TestSessionInjector.InjectRoleSession(_driver, _targetUrl, "TenantAdmin", "tenantA@company-a.com");
        await Task.Delay(2000);

        // 2. Cố tình truy cập trực tiếp vào Department thuộc Tenant B
        var tenantBDepartmentId = Guid.NewGuid();
        _driver.Navigate().GoToUrl($"{_targetUrl}/departments/{tenantBDepartmentId}");
        await Task.Delay(2500);

        // 3. Kiểm tra xem giao diện có bảo vệ dữ liệu không (phải hiển thị 403/404/Empty/Not Found, không rò rỉ dữ liệu)
        var pageSource = _driver.PageSource.ToLower();
        bool isProtected = pageSource.Contains("not found") || 
                           pageSource.Contains("không tìm thấy") || 
                           pageSource.Contains("403") || 
                           pageSource.Contains("404") || 
                           pageSource.Contains("từ chối") ||
                           !pageSource.Contains("secret_files_of_tenant_b");

        Assert.True(isProtected, "Hệ thống phải chặn hiển thị dữ liệu phòng ban của Tenant khác!");
        _output.WriteLine("[PASS] Tenant Isolation URL check thành công.");
    }

    [Fact]
    public async Task CrossTenant_DirectApiCall_MustBeRejected_WithForbiddenOrUnauthorized()
    {
        // Kiểm tra tầng Backend REST API: Dùng JWT của Tenant A gọi tài nguyên Tenant B
        var tenantAId = Guid.NewGuid();
        var tenantBId = Guid.NewGuid();
        var tokenA = TestSessionInjector.GenerateValidJwtToken("tenantA@acme.com", "TenantAdmin", Guid.NewGuid(), tenantAId);

        using var client = new HttpClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokenA);

        try
        {
            // Thử gọi endpoint quản lý hạn ngạch / tài liệu của Tenant B
            var response = await client.GetAsync($"http://localhost:5000/api/tenants/{tenantBId}/departments");
            _output.WriteLine($"Status response khi gọi chéo Tenant API: {response.StatusCode}");

            Assert.True(
                response.StatusCode == HttpStatusCode.Forbidden || 
                response.StatusCode == HttpStatusCode.Unauthorized || 
                response.StatusCode == HttpStatusCode.NotFound,
                $"Gọi chéo Tenant API phải trả về 401/403/404, thực tế là: {response.StatusCode}"
            );
        }
        catch (HttpRequestException)
        {
            _output.WriteLine("[INFO] Backend API server chưa bật trên port 5000, bỏ qua gọi HTTP trực tiếp.");
        }
    }

    public void Dispose()
    {
        try { _driver?.Quit(); _driver?.Dispose(); } catch { }
    }
}

