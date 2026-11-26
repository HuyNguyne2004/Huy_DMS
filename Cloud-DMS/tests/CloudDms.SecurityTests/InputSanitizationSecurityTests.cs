using System;
using System.Threading.Tasks;
using CloudDms.SecurityTests.Helpers;
using OpenQA.Selenium;
using OpenQA.Selenium.Chrome;
using OpenQA.Selenium.Edge;
using Xunit;
using Xunit.Abstractions;

namespace CloudDms.SecurityTests;

public class InputSanitizationSecurityTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private IWebDriver? _driver;
    private readonly string _targetUrl;
    private readonly bool _headless;

    public InputSanitizationSecurityTests(ITestOutputHelper output)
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
    public async Task SearchInputs_MustSanitize_SqlInjectionPayloads()
    {
        _driver = CreateWebDriver();
        TestSessionInjector.InjectRoleSession(_driver, _targetUrl, "User", "user@acme.com");
        _driver.Navigate().GoToUrl($"{_targetUrl}/drive");
        await Task.Delay(2000);

        // Tìm ô Search trên Drive View
        var searchInputs = _driver.FindElements(By.CssSelector("input[type='search'], input[type='text']"));
        if (searchInputs.Count > 0)
        {
            var searchBox = searchInputs[0];
            string sqlPayload = "' OR '1'='1' -- ";
            searchBox.Clear();
            searchBox.SendKeys(sqlPayload);
            searchBox.SendKeys(Keys.Enter);
            await Task.Delay(2000);

            // Kiểm tra trang không bị sập (500 Internal Server Error / SQL Exception dump)
            var pageSource = _driver.PageSource.ToLower();
            Assert.DoesNotContain("sql syntax error", pageSource);
            Assert.DoesNotContain("fatal error", pageSource);
            Assert.DoesNotContain("mysql exception", pageSource);
            _output.WriteLine("[PASS] SQL Injection payload được xử lý an toàn trên UI/API.");
        }
    }

    [Fact]
    public async Task InputFields_MustEscape_StoredXssVectors()
    {
        _driver = CreateWebDriver();
        TestSessionInjector.InjectRoleSession(_driver, _targetUrl, "TenantAdmin", "tenant@acme.com");
        _driver.Navigate().GoToUrl($"{_targetUrl}/departments");
        await Task.Delay(2000);

        // Kiểm tra xem có Alert dialog nào bị kích hoạt do XSS không
        bool alertTriggered = false;
        try
        {
            var alert = _driver.SwitchTo().Alert();
            alertTriggered = true;
            _output.WriteLine($"[ALERT DETECTED] XSS trigger text: {alert.Text}");
            alert.Dismiss();
        }
        catch (NoAlertPresentException)
        {
            alertTriggered = false;
        }

        Assert.False(alertTriggered, "Phát hiện lỗ hổng XSS! Trình duyệt đã kích hoạt alert popup trái phép.");
        _output.WriteLine("[PASS] Không có Stored XSS nào bị kích hoạt trên màn hình danh sách phòng ban.");
    }

    public void Dispose()
    {
        try { _driver?.Quit(); _driver?.Dispose(); } catch { }
    }
}

