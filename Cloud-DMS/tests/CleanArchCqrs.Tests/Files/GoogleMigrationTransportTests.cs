using System.Net;
using System.Net.Http.Headers;
using System.Text;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Infrastructure.StorageMigrations;
using Google.Apis.Drive.v3;
using Google.Apis.Http;
using Google.Apis.Services;

namespace CleanArchCqrs.Tests.Files;

public class GoogleMigrationTransportTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(respond(request));
    }
    private sealed class Factory(HttpMessageHandler handler) : Google.Apis.Http.IHttpClientFactory
    {
        public ConfigurableHttpClient CreateHttpClient(CreateHttpClientArgs args) => new(new ConfigurableMessageHandler(handler));
    }
    private static HttpResponseMessage Json(string value) => new(HttpStatusCode.OK) { Content = new StringContent(value, Encoding.UTF8, "application/json") };
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task EnforcesExactRangeAndFingerprint(bool honored)
    {
        var handler = new Handler(request =>
        {
            if (!request.RequestUri!.Query.Contains("alt=media")) return Json("{\"id\":\"object\",\"size\":\"5\",\"mimeType\":\"application/zip\",\"version\":\"7\"}");
            Assert.Equal("bytes=1-3", request.Headers.Range!.ToString());
            Assert.Contains(request.Headers.AcceptEncoding, x => x.Value == "identity");
            var response = new HttpResponseMessage(honored ? HttpStatusCode.PartialContent : HttpStatusCode.OK) { Content = new ByteArrayContent([2, 3, 4]) };
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(1, 3, 5); return response;
        });
        using var endpoint = new GoogleMigrationEndpoint(new DriveService(new BaseClientService.Initializer { HttpClientFactory = new Factory(handler) }), null);
        if (!honored) await Assert.ThrowsAsync<StorageMigrationException>(() => endpoint.ReadAsync("object", "7", 1, 3, default));
        else { await using var stream = await endpoint.ReadAsync("object", "7", 1, 3, default); var bytes = new byte[3]; await stream.ReadExactlyAsync(bytes); Assert.Equal(new byte[] { 2, 3, 4 }, bytes); }
        await Assert.ThrowsAsync<StorageMigrationException>(() => endpoint.ReadAsync("object", "old-version", 1, 3, default));
    }
    [Fact]
    public async Task ChecksEveryPermissionPageBeforeAcceptingRoot()
    {
        var pages = 0;
        var handler = new Handler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("about")) return Json("{\"user\":{\"permissionId\":\"owner\"}}");
            if (path.EndsWith("permissions")) return ++pages == 1
                ? Json("{\"nextPageToken\":\"second\",\"permissions\":[{\"type\":\"user\"}]}")
                : Json("{\"permissions\":[{\"type\":\"anyone\"}]}");
            return Json("{\"id\":\"private-root\",\"mimeType\":\"application/vnd.google-apps.folder\"}");
        });
        using var endpoint = new GoogleMigrationEndpoint(new DriveService(new BaseClientService.Initializer { HttpClientFactory = new Factory(handler) }), null);
        var error = await Assert.ThrowsAsync<StorageMigrationException>(() => endpoint.IdentityAsync(default));
        Assert.Equal("PUBLIC_STORAGE_ROOT", error.Message); Assert.Equal(2, pages);
    }
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public async Task DeletesOnlyAnEmptyManagedFolder(bool empty)
    {
        var deletes = 0;
        var handler = new Handler(request =>
        {
            if (request.Method == HttpMethod.Delete) { deletes++; return new HttpResponseMessage(HttpStatusCode.NoContent); }
            if (request.RequestUri!.AbsolutePath.EndsWith("managed-folder")) return Json("{\"mimeType\":\"application/vnd.google-apps.folder\"}");
            return Json(empty ? "{\"files\":[]}" : "{\"files\":[{\"id\":\"unmanaged-child\"}]}");
        });
        using var endpoint = new GoogleMigrationEndpoint(new DriveService(new BaseClientService.Initializer { HttpClientFactory = new Factory(handler) }), null);
        Assert.Equal(empty, await endpoint.DeleteEmptyFolderAsync("managed-folder", default)); Assert.Equal(empty ? 1 : 0, deletes);
    }
    [Fact]
    public async Task UsesPreGeneratedIdAndRecoversRemoteOffset()
    {
        var handler = new Handler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("generateIds")) return Json("{\"ids\":[\"reserved-file-id\"]}");
            if (request.Method == HttpMethod.Post)
            {
                var body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                Assert.Contains("reserved-file-id", body); Assert.Contains("destination-parent", body);
                var response = Json("{}"); response.Headers.Location = new Uri("https://www.googleapis.com/upload/drive/v3/files?upload_id=test"); return response;
            }
            var partial = new HttpResponseMessage((HttpStatusCode)308); partial.Headers.TryAddWithoutValidation("Range", "bytes=0-3"); return partial;
        });
        using var endpoint = new GoogleMigrationEndpoint(new DriveService(new BaseClientService.Initializer { HttpClientFactory = new Factory(handler) }), null);
        var id = await endpoint.PrepareAsync(Guid.NewGuid(), "destination-parent", "application/zip", 5, default);
        Assert.Equal("reserved-file-id", id);
        var session = await endpoint.BeginAsync(id, "destination-parent", "application/zip", 5, default);
        Assert.Equal(4, await endpoint.OffsetAsync(session, 5, default));
    }
}
