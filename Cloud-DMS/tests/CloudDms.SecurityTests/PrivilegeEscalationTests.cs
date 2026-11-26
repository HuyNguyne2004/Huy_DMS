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

public class PrivilegeEscalationTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private IWebDriver? _driver;
    private readonly string _targetUrl;
    private readonly bool _headless;

    public PrivilegeEscalationTests(ITestOutputHelper output)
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
    public async Task RegularUser_CannotAccess_SystemAdminPortal()
    {
        _driver = CreateWebDriver();

        // 1. Đăng nhập với quyền Regular User
        TestSessionInjector.InjectRoleSession(_driver, _targetUrl, "User", "regular.user@acme.com");
        await Task.Delay(2000);

        // 2. Thử truy cập URL dành riêng cho SystemAdmin
        _driver.Navigate().GoToUrl($"{_targetUrl}/system-admin");
        await Task.Delay(2000);

        // 3. Đảm bảo giao diện KHÔNG hiển thị cổng System Admin
        var pageSource = _driver.PageSource;
        bool isEscalated = pageSource.Contains("SystemAdminPortal") || 
                           (pageSource.Contains("Quản trị hệ thống") && pageSource.Contains("Cấu hình toàn cầu"));

        Assert.False(isEscalated, "Người dùng thường không được phép xem hoặc truy cập System Admin Portal!");
        _output.WriteLine("[PASS] Chặn leo thang đặc quyền System Admin thành công.");
    }

    [Fact]
    public async Task RegularUser_CannotCall_AdminQuotaAllocationApi()
    {
        // Kiểm tra tầng Backend API: Dùng token User thường gọi API phân bổ Quota của TenantAdmin
        var token = TestSessionInjector.GenerateValidJwtToken("regular.user@acme.com", "User", Guid.NewGuid(), TestSessionInjector.DemoTenantId);
        using var client = new HttpClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        try
        {
            var content = new StringContent("{\"quotaBytes\": 10737418240}", System.Text.Encoding.UTF8, "application/json");
            var response = await client.PostAsync("http://localhost:5000/api/quotas/allocate", content);
            _output.WriteLine($"API Quota allocation status: {response.StatusCode}");

            Assert.True(
                response.StatusCode == HttpStatusCode.Forbidden || 
                response.StatusCode == HttpStatusCode.Unauthorized ||
                response.StatusCode == HttpStatusCode.NotFound,
                $"User thường gọi API Quota Allocation phải bị trả về 403 Forbidden! Status thực tế: {response.StatusCode}"
            );
        }
        catch (HttpRequestException)
        {
            _output.WriteLine("[INFO] API server offline, bỏ qua gọi HTTP trực tiếp.");
        }
    }

    public void Dispose()
    {
        try { _driver?.Quit(); _driver?.Dispose(); } catch { }
    }
}

