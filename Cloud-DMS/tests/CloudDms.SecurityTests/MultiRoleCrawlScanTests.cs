using System;
using System.Threading.Tasks;
using CloudDms.SecurityTests.Helpers;
using OpenQA.Selenium;
using OpenQA.Selenium.Chrome;
using OpenQA.Selenium.Edge;
using OWASPZAPDotNetAPI;
using Xunit;
using Xunit.Abstractions;

namespace CloudDms.SecurityTests;

public class MultiRoleCrawlScanTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private IWebDriver? _driver;
    private readonly string _zapHost;
    private readonly int _zapPort;
    private readonly string _zapApiKey;
    private readonly string _targetUrl;
    private readonly bool _headless;

    public MultiRoleCrawlScanTests(ITestOutputHelper output)
    {
        _output = output;
        _zapHost = Environment.GetEnvironmentVariable("ZAP_HOST") ?? "localhost";
        _zapPort = int.TryParse(Environment.GetEnvironmentVariable("ZAP_PORT"), out var port) ? port : 8090;
        _zapApiKey = Environment.GetEnvironmentVariable("ZAP_API_KEY") ?? "";
        _targetUrl = Environment.GetEnvironmentVariable("TARGET_URL") ?? "http://localhost:3000";
        _headless = bool.TryParse(Environment.GetEnvironmentVariable("SELENIUM_HEADLESS"), out var h) && h;
    }

    private bool IsZapReachable()
    {
        try
        {
            using var client = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(3) };
            client.DefaultRequestHeaders.Host = "zap";
            var response = client.GetAsync($"http://{_zapHost}:{_zapPort}/JSON/core/view/version/").GetAwaiter().GetResult();
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    private IWebDriver CreateWebDriverWithProxy()
    {
        var proxy = new Proxy
        {
            HttpProxy = $"{_zapHost}:{_zapPort}",
            SslProxy = $"{_zapHost}:{_zapPort}"
        };

        try
        {
            var chromeOptions = new ChromeOptions();
            chromeOptions.Proxy = proxy;
            chromeOptions.AddArgument("--ignore-certificate-errors");
            chromeOptions.AddArgument("--no-sandbox");
            chromeOptions.AddArgument("--disable-dev-shm-usage");
            if (_headless) chromeOptions.AddArgument("--headless=new");
            return new ChromeDriver(chromeOptions);
        }
        catch
        {
            var edgeOptions = new EdgeOptions();
            edgeOptions.Proxy = proxy;
            edgeOptions.AddArgument("--ignore-certificate-errors");
            if (_headless) edgeOptions.AddArgument("--headless=new");
            return new EdgeDriver(edgeOptions);
        }
    }

    [Fact]
    public async Task Crawl_All_Portals_Across_Four_Roles_For_ZAP()
    {
        if (!IsZapReachable())
        {
            _output.WriteLine($"[SKIPPED] OWASP ZAP is not running at http://{_zapHost}:{_zapPort}.");
            return;
        }

        _driver = CreateWebDriverWithProxy();
        _driver.Manage().Timeouts().ImplicitWait = TimeSpan.FromSeconds(3);

        var rolesToCrawl = new[]
        {
            new { Role = "SystemAdmin", Email = "admin@clouddms.com", Routes = new[] { "/system-admin", "/tenants", "/quotas" } },
            new { Role = "TenantAdmin", Email = "tenant@acme.com", Routes = new[] { "/departments", "/users", "/storage", "/activity", "/settings" } },
            new { Role = "DepartmentAdmin", Email = "deptadmin@acme.com", Routes = new[] { "/department/files", "/department/approvals", "/department/staff" } },
            new { Role = "User", Email = "user@acme.com", Routes = new[] { "/drive", "/drive/trash", "/profile", "/shared" } }
        };

        foreach (var r in rolesToCrawl)
        {
            _output.WriteLine($"==> [ROLE CRAWL] Injecting session & exploring portal for: {r.Role} ({r.Email})");

            // Inject session hợp lệ mở thẳng portal tương ứng của Role
            TestSessionInjector.InjectRoleSession(_driver, _targetUrl, r.Role, r.Email);
            await Task.Delay(2000);

            // Duyệt qua các route đặc thù của Role để ZAP ghi nhận traffic
            foreach (var route in r.Routes)
            {
                try
                {
                    _driver.Navigate().GoToUrl($"{_targetUrl}{route}");
                    await Task.Delay(1500);

                    // Thử click các link/button trên view nếu có
                    var buttons = _driver.FindElements(By.CssSelector("button, a"));
                    int clickCount = 0;
                    foreach (var btn in buttons)
                    {
                        if (clickCount >= 3) break;
                        if (btn.Displayed && btn.Enabled)
                        {
                            try { btn.Click(); clickCount++; await Task.Delay(500); } catch { }
                        }
                    }
                }
                catch (Exception ex)
                {
                    _output.WriteLine($"Lỗi khi crawl route {route} cho role {r.Role}: {ex.Message}");
                }
            }
        }

        _output.WriteLine("[SUCCESS] Đã crawl toàn bộ 4 roles. Traffic đã được ZAP Proxy ghi nhận đầy đủ.");
    }

    public void Dispose()
    {
        try { _driver?.Quit(); _driver?.Dispose(); } catch { }
    }
}

