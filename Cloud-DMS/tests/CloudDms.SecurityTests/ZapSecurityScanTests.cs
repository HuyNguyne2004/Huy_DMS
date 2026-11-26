using System;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using OpenQA.Selenium;
using OpenQA.Selenium.Chrome;
using OpenQA.Selenium.Edge;
using OpenQA.Selenium.Support.UI;
using OWASPZAPDotNetAPI;
using Xunit;
using Xunit.Abstractions;

namespace CloudDms.SecurityTests;

public class ZapSecurityScanTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private IWebDriver? _driver;
    private readonly string _zapHost;
    private readonly int _zapPort;
    private readonly string _zapApiKey;
    private readonly string _targetUrl;
    private readonly bool _headless;

    public ZapSecurityScanTests(ITestOutputHelper output)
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
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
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
            edgeOptions.Proxy = proxy;
            edgeOptions.AddArgument("--ignore-certificate-errors");
            if (_headless)
            {
                edgeOptions.AddArgument("--headless=new");
            }
            return new EdgeDriver(edgeOptions);
        }
    }

    [Fact]
    public async Task Run_Full_Crawl_And_DAST_Scan()
    {
        // 1. Kiểm tra ZAP Proxy trước khi bắt đầu
        if (!IsZapReachable())
        {
            _output.WriteLine($"[SKIPPED] OWASP ZAP is not running at http://{_zapHost}:{_zapPort}.");
            _output.WriteLine("Start ZAP first via: docker run -p 8090:8080 -i zaproxy/zap-stable zap.sh -daemon -host 0.0.0.0 -port 8080 -config api.disablekey=true");
            return;
        }

        _driver = CreateWebDriverWithProxy();
        _driver.Manage().Timeouts().ImplicitWait = TimeSpan.FromSeconds(5);
        _driver.Manage().Window.Maximize();

        _output.WriteLine($"[1/5] Bắt đầu duyệt ứng dụng tại: {_targetUrl} qua ZAP Proxy {_zapHost}:{_zapPort}");
        _driver.Navigate().GoToUrl(_targetUrl);

        // 2. Tự động xác thực tài khoản (LoginPage Cloud-DMS-FE)
        try
        {
            var wait = new WebDriverWait(_driver, TimeSpan.FromSeconds(10));
            var emailInput = wait.Until(d => d.FindElement(By.CssSelector("input[type='email']")));
            var passwordInput = _driver.FindElement(By.CssSelector("input[type='password']"));
            var submitBtn = _driver.FindElement(By.CssSelector("button[type='submit']"));

            emailInput.Clear();
            emailInput.SendKeys("admin@clouddms.com");

            passwordInput.Clear();
            passwordInput.SendKeys("Admin@123");

            submitBtn.Click();
            _output.WriteLine("[2/5] Đã gửi thông tin đăng nhập admin@clouddms.com");
            await Task.Delay(4000);
        }
        catch (WebDriverTimeoutException)
        {
            _output.WriteLine("[INFO] Trang không hiển thị form đăng nhập hoặc đã được đăng nhập trước đó.");
        }

        // 3. Tương tác với các phân hệ để ZAP ghi nhận toàn bộ API routes
        _output.WriteLine("[3/5] Crawl tương tác với các trang chức năng...");
        
        // Thử click các menu hoặc điều hướng các view chính
        var testRoutes = new[] { "/files", "/departments", "/tenants", "/quotas" };
        foreach (var route in testRoutes)
        {
            try
            {
                _driver.Navigate().GoToUrl($"{_targetUrl}{route}");
                await Task.Delay(2500);
            }
            catch (Exception ex)
            {
                _output.WriteLine($"Lỗi khi điều hướng {route}: {ex.Message}");
            }
        }

        // 4. Kích hoạt Active Scan từ OWASP ZAP Client
        _output.WriteLine("[4/5] Kích hoạt OWASP ZAP Active Scan...");
        var zapClient = new ClientApi(_zapHost, _zapPort, _zapApiKey);

        string scanId;
        try
        {
            // url, recurse, inscopeonly, scanpolicyname, method, postdata, contextid
            var scanResponse = zapClient.ascan.scan(_targetUrl, "true", "false", null, null, null, null);
            scanId = ((ApiResponseElement)scanResponse).Value;
            _output.WriteLine($"ZAP Active Scan started with ID: {scanId}");
        }
        catch (Exception ex)
        {
            _output.WriteLine($"Không thể kích hoạt Active Scan (ZAP có thể đang chạy chế độ Safe): {ex.Message}");
            scanId = "0";
        }

        if (scanId != "0")
        {
            int progress = 0;
            int timeoutSeconds = 180; // Giới hạn chờ 3 phút cho quick scan
            int elapsed = 0;

            while (progress < 100 && elapsed < timeoutSeconds)
            {
                await Task.Delay(5000);
                elapsed += 5;
                try
                {
                    var statusResponse = zapClient.ascan.status(scanId);
                    progress = int.Parse(((ApiResponseElement)statusResponse).Value);
                    _output.WriteLine($"Tiến độ ZAP Active Scan: {progress}% ({elapsed}s)");
                }
                catch
                {
                    break;
                }
            }
        }

        // 5. Xuất báo cáo HTML
        _output.WriteLine("[5/5] Thu thập kết quả và xuất báo cáo...");
        var reportDir = Path.Combine(AppContext.BaseDirectory, "TestResults");
        Directory.CreateDirectory(reportDir);
        var reportPath = Path.Combine(reportDir, "SecurityReport_ZAP.html");

        try
        {
            byte[] reportHtml = zapClient.core.htmlreport();
            await File.WriteAllBytesAsync(reportPath, reportHtml);
            _output.WriteLine($"BÁO CÁO BẢO MẬT ĐÃ ĐƯỢC LƯU TẠI: {reportPath}");
        }
        catch (Exception ex)
        {
            _output.WriteLine($"Lỗi khi tải HTML report từ ZAP: {ex.Message}");
        }

        // Thu thập tổng số alert
        try
        {
            var alertsResponse = zapClient.core.alerts(_targetUrl, "0", "100", null);
            _output.WriteLine($"Tổng số alerts tìm thấy: {alertsResponse}");
        }
        catch
        {
            // Ignore
        }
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
            // Ignore driver cleanup exceptions
        }
    }
}
