using System.Net;
using CleanArchCqrs.Infrastructure.Services.Storage;
using Google.Apis.Drive.v3;
using Google.Apis.Http;
using Google.Apis.Services;

namespace CleanArchCqrs.Tests.Files;

/// <summary>
/// Xoá vật lý trên Google Drive là buoc duy nhat giai phong dung luong that. Ba hanh vi duoi day
/// la hop dong cua no: gui dung co supportsAllDrives, coi 404 la da xoa, va KHONG nuot ly do khi
/// Google tu choi — vi nuot ly do thi outbox retry vo han ma khong ai chan doan duoc.
/// </summary>
public sealed class GoogleDriveDeleteTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(respond(request));
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : Google.Apis.Http.IHttpClientFactory
    {
        public ConfigurableHttpClient CreateHttpClient(CreateHttpClientArgs args) =>
            new(new ConfigurableMessageHandler(handler));
    }

    private static GoogleDriveStorageService Service(Handler handler) =>
        new(new DriveService(new BaseClientService.Initializer { HttpClientFactory = new Factory(handler) }));

    private static HttpResponseMessage Error(HttpStatusCode status, string reason) =>
        new(status)
        {
            Content = new StringContent($"{{\"error\":{{\"code\":{(int)status},"
                + $"\"message\":\"{reason}\",\"errors\":[{{\"reason\":\"{reason}\"}}]}}}}",
                System.Text.Encoding.UTF8, "application/json")
        };

    [Fact]
    public async Task DeleteFileAsync_GuiSupportsAllDrives()
    {
        // Files.Create da bat co nay, nen file co the nam trong shared drive. Neu Delete khong bat
        // thi Google tra 404 va he thong ghi nhan "da xoa" cho mot file con nguyen tren Drive.
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
        var sut = Service(handler);

        await sut.DeleteFileAsync("file-id-123");

        var query = Assert.Single(handler.Requests).RequestUri!.Query;
        Assert.Contains("supportsAllDrives=true", query);
    }

    [Fact]
    public async Task DeleteFileAsync_Tra404_ThiCoiNhuDaXoa()
    {
        var handler = new Handler(_ => Error(HttpStatusCode.NotFound, "notFound"));
        var sut = Service(handler);

        Assert.True(await sut.DeleteFileAsync("file-id-123"));
    }

    [Fact]
    public async Task DeleteFileAsync_Google403_ThiNemChuKhongNuotLyDo()
    {
        // 403 insufficientFilePermissions khong bao gio tu khoi phuc. Truoc day no bi bien thanh
        // "return false", roi tang tren ném IOException("PHYSICAL_DELETE_UNCONFIRMED") — mat sach
        // nguyen nhan that.
        var handler = new Handler(_ => Error(HttpStatusCode.Forbidden, "insufficientFilePermissions"));
        var sut = Service(handler);

        var error = await Assert.ThrowsAsync<Google.GoogleApiException>(
            () => sut.DeleteFileAsync("file-id-123"));
        Assert.Equal(HttpStatusCode.Forbidden, error.HttpStatusCode);
    }
}
