using System.Net;
using CleanArchCqrs.Infrastructure.Services.Storage;
using Google.Apis.Drive.v3;
using Google.Apis.Http;
using Google.Apis.Services;

namespace CleanArchCqrs.Tests.Files;

/// <summary>
/// Mot provider Google Drive khong tu noi no thuoc tai khoan nao, nen khi dung luong gan het thi
/// nguoi van hanh khong biet phai mo Drive cua ai. About.Get da duoc goi san de lay quota — xin
/// luon truong user thi biet email, khong ton them request nao.
/// </summary>
public sealed class GoogleDriveAccountEmailTests
{
    private sealed class Handler(string json) : HttpMessageHandler
    {
        public List<Uri> Urls { get; } = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Urls.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : Google.Apis.Http.IHttpClientFactory
    {
        public ConfigurableHttpClient CreateHttpClient(CreateHttpClientArgs args) =>
            new(new ConfigurableMessageHandler(handler));
    }

    private static GoogleDriveStorageService Service(Handler handler) =>
        new(new DriveService(new BaseClientService.Initializer { HttpClientFactory = new Factory(handler) }));

    private const string AboutJson = """
        {
          "storageQuota": { "limit": "16106127360", "usage": "377000000" },
          "user": { "emailAddress": "chu.kho@gmail.com", "displayName": "Chu Kho" }
        }
        """;

    [Fact]
    public async Task GetProviderQuotaAsync_TraVeEmailTaiKhoan()
    {
        var handler = new Handler(AboutJson);

        var quota = await Service(handler).GetProviderQuotaAsync();

        Assert.Equal("chu.kho@gmail.com", quota.AccountEmail);
    }

    [Fact]
    public async Task GetProviderQuotaAsync_XinCaStorageQuotaVaUser()
    {
        var handler = new Handler(AboutJson);

        await Service(handler).GetProviderQuotaAsync();

        var query = Uri.UnescapeDataString(Assert.Single(handler.Urls).Query);
        Assert.Contains("storageQuota", query);
        Assert.Contains("user", query);
    }

    [Fact]
    public async Task GetProviderQuotaAsync_KhongCoUser_ThiEmailLaNull()
    {
        var handler = new Handler("""{ "storageQuota": { "limit": "16106127360", "usage": "0" } }""");

        var quota = await Service(handler).GetProviderQuotaAsync();

        Assert.Null(quota.AccountEmail);
        Assert.Equal(16106127360L, quota.TotalCapacityBytes);
    }
}
