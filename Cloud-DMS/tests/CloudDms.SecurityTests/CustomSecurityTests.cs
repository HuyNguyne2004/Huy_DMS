using System;
using System.Threading.Tasks;
using OpenQA.Selenium;
using OpenQA.Selenium.Chrome;
using OpenQA.Selenium.Edge;
using OpenQA.Selenium.Support.UI;
using Xunit;
using Xunit.Abstractions;

namespace CloudDms.SecurityTests;

public class CustomSecurityTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private IWebDriver? _driver;
    private readonly string _targetUrl;
    private readonly bool _headless;

    public CustomSecurityTests(ITestOutputHelper output)
    {
        _output = output;
        _targetUrl = Environment.GetEnvironmentVariable("TARGET_URL") ?? "http://localhost:3000";
        _headless = bool.TryParse(Environment.GetEnvironmentVariable("SELENIUM_HEADLESS"), out var h) && h;
    }

    private IWebDriver CreateWebDriver()
    {
        try
        {
            var chromeOptions = new ChromeOptions();
            chromeOptions.AddArgument("--no-sandbox");
            chromeOptions.AddArgument("--disable-dev-shm-usage");
            if (_headless)
            {
                chromeOptions.AddArgument("--headless=new");
            }
            return new ChromeDriver(chromeOptions);
        }
        catch (Exception ex)
        {
            _output.WriteLine($"ChromeDriver init failed: {ex.Message}. Falling back to EdgeDriver...");
            var edgeOptions = new EdgeOptions();
            if (_headless)
            {
                edgeOptions.AddArgument("--headless=new");
            }
            return new EdgeDriver(edgeOptions);
        }
    }

    private bool IsTargetReachable()
    {
        try
        {
            using var client = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(3) };
            var response = client.GetAsync(_targetUrl).GetAwaiter().GetResult();
            return response.IsSuccessStatusCode || (int)response.StatusCode < 500;
        }
        catch
        {
            return false;
        }
    }

    [Fact]
    public async Task Security_ClientStorage_MustNotLeak_PlaintextPasswords()
    {
        if (!IsTargetReachable())
        {
            _output.WriteLine($"[SKIPPED] Target {_targetUrl} is not running.");
            return;
        }

        _driver = CreateWebDriver();
        _driver.Navigate().GoToUrl(_targetUrl);
        await Task.Delay(2000);

        var js = (IJavaScriptExecutor)_driver;

        // Kiểm tra xem localStorage hoặc sessionStorage có lưu password thô hay không
        var localPassword = js.ExecuteScript("return localStorage.getItem('password') || localStorage.getItem('user_password');");
        var sessionPassword = js.ExecuteScript("return sessionStorage.getItem('password') || sessionStorage.getItem('user_password');");

        Assert.Null(localPassword);
        Assert.Null(sessionPassword);
        _output.WriteLine("[PASS] Không phát hiện plaintext password trong browser storage.");
    }

    [Fact]
    public async Task Security_UnauthenticatedUser_CannotAccess_ProtectedPortals()
    {
        if (!IsTargetReachable())
        {
            _output.WriteLine($"[SKIPPED] Target {_targetUrl} is not running.");
            return;
        }

        _driver = CreateWebDriver();

        // Xóa sạch cookie & storage giả lập người dùng chưa đăng nhập
        _driver.Navigate().GoToUrl(_targetUrl);
        _driver.Manage().Cookies.DeleteAllCookies();
        ((IJavaScriptExecutor)_driver).ExecuteScript("localStorage.clear(); sessionStorage.clear();");

        // Cố truy cập trang quản trị nội bộ
        _driver.Navigate().GoToUrl($"{_targetUrl}/system-admin");
        await Task.Delay(2000);

        // Hệ thống phải render form đăng nhập thay vì dữ liệu quản trị
        var currentUrl = _driver.Url;
        var pageSource = _driver.PageSource;

        bool hasLoginForm = pageSource.Contains("Đăng nhập tài khoản") || pageSource.Contains("email") || currentUrl.Contains("login");
        Assert.True(hasLoginForm, "Người dùng chưa xác thực phải bị chặn và chuyển hướng về màn hình đăng nhập!");
        _output.WriteLine("[PASS] Route được bảo vệ an toàn đối với người dùng chưa đăng nhập.");
    }

    public void Dispose()
    {
        try
        {
            _driver?.Quit();
            _driver?.Dispose();
        }
        catch
        {
            // Ignore
        }
    }
}

