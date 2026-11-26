using System.Net;
using System.Net.Http.Headers;
using CleanArchCqrs.Infrastructure.Services.Storage;
using Google.Apis.Drive.v3;
using Google.Apis.Http;
using Google.Apis.Services;

namespace CleanArchCqrs.Tests.Files;

public sealed class GoogleDriveRangeTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Ranges { get; } = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Contains("alt=media", request.RequestUri!.Query);
            Ranges.Add(request.Headers.Range?.ToString() ?? "full");
            return Task.FromResult(respond(request));
        }
    }
    private sealed class Factory(HttpMessageHandler handler) : Google.Apis.Http.IHttpClientFactory
    {
        public ConfigurableHttpClient CreateHttpClient(CreateHttpClientArgs args) =>
            new(new ConfigurableMessageHandler(handler));
    }
    private static DriveService Drive(Handler handler) => new(new BaseClientService.Initializer
        { HttpClientFactory = new Factory(handler) });
    private static HttpResponseMessage Partial(long start, long end, int length, string etag = "\"stable\"")
    {
        var response = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(new byte[length]) };
        response.Content.Headers.ContentRange = new ContentRangeHeaderValue(start, end, 1000);
        response.Headers.ETag = EntityTagHeaderValue.Parse(etag);
        return response;
    }

    [Fact]
    public async Task UsesExactRangeAndConditionalIdentityWithoutFullDownload()
    {
        var handler = new Handler(request =>
        {
            Assert.Contains(request.Headers.AcceptEncoding, value => value.Value == "identity");
            var range = request.Headers.Range!.Ranges.Single();
            if (range.From == 20) Assert.Equal("\"stable\"", request.Headers.IfMatch.Single().Tag);
            return Partial(range.From!.Value, range.To!.Value, 5);
        });
        using var drive = Drive(handler);
        var storage = new GoogleDriveStorageService(drive);
        await using (var first = await storage.OpenRangeAsync("opaque-drive-id", 10, 5, default))
            await first.CopyToAsync(Stream.Null);
        await using (var second = await storage.OpenRangeAsync("opaque-drive-id", 20, 5, default))
            await second.CopyToAsync(Stream.Null);
        Assert.Equal(new[] { "bytes=10-14", "bytes=20-24" }, handler.Ranges);
    }

    [Theory]
    [InlineData("ignored")]
    [InlineData("wrong-offset")]
    [InlineData("compressed")]
    [InlineData("wrong-length")]
    public async Task RejectsInvalidRangeResponsesWithoutFallback(string failure)
    {
        var handler = new Handler(_ =>
        {
            var response = Partial(failure == "wrong-offset" ? 0 : 10, 14, failure == "wrong-length" ? 6 : 5);
            if (failure == "ignored") response.StatusCode = HttpStatusCode.OK;
            if (failure == "compressed") response.Content.Headers.ContentEncoding.Add("gzip");
            return response;
        });
        using var drive = Drive(handler);
        await Assert.ThrowsAsync<InvalidDataException>(() => new GoogleDriveStorageService(drive)
            .OpenRangeAsync("id", 10, 5, default));
        Assert.Single(handler.Ranges);
    }

    [Fact]
    public async Task RejectsObjectIdentityChangeBetweenRanges()
    {
        var calls = 0;
        var handler = new Handler(_ => Partial(10, 14, 5, ++calls == 1 ? "\"first\"" : "\"changed\""));
        using var drive = Drive(handler);
        var storage = new GoogleDriveStorageService(drive);
        await using var first = await storage.OpenRangeAsync("id", 10, 5, default);
        await Assert.ThrowsAsync<InvalidDataException>(() => storage.OpenRangeAsync("id", 10, 5, default));
    }
}
