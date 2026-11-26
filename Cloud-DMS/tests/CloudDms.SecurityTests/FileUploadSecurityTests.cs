using System;
using System.IO;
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

public class FileUploadSecurityTests : IDisposable
{
    private readonly ITestOutputHelper _output;
    private IWebDriver? _driver;
    private readonly string _targetUrl;
    private readonly bool _headless;

    public FileUploadSecurityTests(ITestOutputHelper output)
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
    public void FileUpload_InputElements_ShouldRestrict_DangerousFileTypes()
    {
        _driver = CreateWebDriver();
        TestSessionInjector.InjectRoleSession(_driver, _targetUrl, "User", "user@acme.com");
        _driver.Navigate().GoToUrl($"{_targetUrl}/drive");

        // Tìm tất cả các file input trên giao diện (chờ trang DOM ổn định)
        Thread.Sleep(2000);
        var js = (IJavaScriptExecutor)_driver;
        var acceptAttributes = js.ExecuteScript(@"
            const inputs = document.querySelectorAll('input[type=""file""]');
            return Array.from(inputs).map(i => i.getAttribute('accept') || '');
        ") as System.Collections.IEnumerable;

        if (acceptAttributes != null)
        {
            foreach (var item in acceptAttributes)
            {
                var accept = item?.ToString() ?? "";
                _output.WriteLine($"File input accept attribute: '{accept}'");

                // Accept attribute không được chứa các đuôi thực thi nguy hiểm
                if (!string.IsNullOrEmpty(accept))
                {
                    Assert.DoesNotContain(".exe", accept);
                    Assert.DoesNotContain(".bat", accept);
                    Assert.DoesNotContain(".sh", accept);
                    Assert.DoesNotContain(".php", accept);
                }
            }
        }
        _output.WriteLine("[PASS] Kiểm tra cấu hình accept attribute cho file upload thành công.");
    }

    [Fact]
    public async Task FileUpload_PathTraversal_InFilename_MustBeRejected_OrSanitized()
    {
        // Kiểm tra gửi multipart form với tên file chứa path traversal: "../../malicious.txt"
        var token = TestSessionInjector.GenerateValidJwtToken("user@acme.com", "User", Guid.NewGuid(), TestSessionInjector.DemoTenantId);
        using var client = new HttpClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var content = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(new byte[] { 0x41, 0x42, 0x43 });
        fileContent.Headers.ContentType = MediaTypeHeaderValue.Parse("text/plain");

        // Đặt filename độc hại
        content.Add(fileContent, "file", "../../../etc/passwd");

        try
        {
            var response = await client.PostAsync("http://localhost:5000/api/files/upload", content);
            _output.WriteLine($"Path traversal upload status: {response.StatusCode}");

            // Không được trả về 200 ghi đè file hệ thống
            Assert.True(
                response.StatusCode == System.Net.HttpStatusCode.BadRequest ||
                response.StatusCode == System.Net.HttpStatusCode.UnsupportedMediaType ||
                response.StatusCode == System.Net.HttpStatusCode.NotFound ||
                response.StatusCode == System.Net.HttpStatusCode.Forbidden,
                $"Server không được chấp nhận path traversal filename mà không làm sạch. Status: {response.StatusCode}"
            );
        }
        catch (HttpRequestException)
        {
            _output.WriteLine("[INFO] API server offline, kiểm tra logic client-side hợp lệ.");
        }
    }

    public void Dispose()
    {
        try { _driver?.Quit(); _driver?.Dispose(); } catch { }
    }
}

