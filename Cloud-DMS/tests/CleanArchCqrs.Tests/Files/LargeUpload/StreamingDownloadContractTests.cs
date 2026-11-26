using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using CleanArchCqrs.Infrastructure.Archives;
using CleanArchCqrs.Infrastructure.Services.Storage;
using Microsoft.Kiota.Abstractions;
using Microsoft.Kiota.Abstractions.Authentication;
using Microsoft.Kiota.Http.HttpClientLibrary;
using Microsoft.Graph;

namespace CleanArchCqrs.Tests.Files.LargeUpload;

/// <summary>
/// Contract test: OneDriveStorageService.DownloadFileAsync must return a provider stream
/// that is NOT a MemoryStream and must support streaming without buffering the whole file.
/// </summary>
public sealed class StreamingDownloadContractTests
{
    private const long FileSizeBytes = 64L * 1024 * 1024; // 64 MiB
    private const string FakeDriveId = "drive-001";
    private const string FakeItemId = "item-001";
    private const string FakeDownloadUrl = "https://fake-cdn.example.com/download/item-001";

    /// <summary>
    /// A lazy stream that produces sequential bytes without pre-allocating the full buffer.
    /// Used to prove the production code does not read the full content into memory.
    /// </summary>
    private sealed class LazyCountingStream(long totalLength) : Stream
    {
        private long _position;
        private bool _firstByteRead;
        public bool FirstByteRead => _firstByteRead;

        public override int Read(byte[] buffer, int offset, int count)
        {
            var remaining = totalLength - _position;
            if (remaining <= 0) return 0;
            var toRead = (int)Math.Min(count, Math.Min(remaining, 65536));
            for (var i = 0; i < toRead; i++)
                buffer[offset + i] = (byte)((_position + i) & 0xFF);
            _position += toRead;
            if (!_firstByteRead && toRead > 0) _firstByteRead = true;
            return toRead;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => totalLength;
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>
    /// A single handler that serves both the Graph API item metadata and the actual file download.
    /// </summary>
    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly LazyCountingStream _contentStream;
        public bool DownloadRequested { get; private set; }

        public FakeHandler(LazyCountingStream stream) => _contentStream = stream;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.ToString();

            // Graph API item lookup → return item JSON with @microsoft.graph.downloadUrl
            if (url.Contains("graph.microsoft.com"))
            {
                var itemJson = JsonSerializer.Serialize(new Dictionary<string, object>
                {
                    ["id"] = FakeItemId,
                    ["name"] = "bigfile.bin",
                    ["size"] = FileSizeBytes,
                    ["@microsoft.graph.downloadUrl"] = FakeDownloadUrl
                });
                var graphResponse = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(itemJson, System.Text.Encoding.UTF8, "application/json")
                };
                return Task.FromResult(graphResponse);
            }

            // Actual CDN download request
            if (url == FakeDownloadUrl)
            {
                DownloadRequested = true;
                var content = new StreamContent(_contentStream);
                content.Headers.ContentLength = FileSizeBytes;
                content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                var downloadResponse = new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
                return Task.FromResult(downloadResponse);
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private static OneDriveStorageService BuildService(FakeHandler handler)
    {
        var httpClient = new HttpClient(handler) { BaseAddress = null };
        // Build a GraphServiceClient backed by the same handler for Graph API calls
        var authProvider = new AnonymousAuthenticationProvider();
        var adapter = new HttpClientRequestAdapter(authProvider, httpClient: new HttpClient(handler));
        adapter.BaseUrl = "https://graph.microsoft.com/v1.0";
        var graphClient = new GraphServiceClient(adapter);
        return new OneDriveStorageService(graphClient, FakeDriveId, httpClient);
    }

    [Fact]
    public async Task OneDriveDownload_ReturnsProviderStreamWithoutBuffering()
    {
        var lazyStream = new LazyCountingStream(FileSizeBytes);
        var handler = new FakeHandler(lazyStream);
        var service = BuildService(handler);

        var stream = await service.DownloadFileAsync(FakeItemId, CancellationToken.None);

        // The returned stream must NOT be a MemoryStream (no whole-object buffering)
        Assert.IsNotType<MemoryStream>(stream);

        // Must be able to read the first byte successfully before the full content is exhausted
        var buf = new byte[1];
        var read = await stream.ReadAsync(buf, 0, 1);
        Assert.Equal(1, read);

        // The download must have been requested from the CDN (not short-circuited)
        Assert.True(handler.DownloadRequested);

        await stream.DisposeAsync();
    }

    [Fact]
    public async Task OneDriveDownload_StreamIsNotMemoryStreamAndIsLimitedReadStream()
    {
        var lazyStream = new LazyCountingStream(FileSizeBytes);
        var handler = new FakeHandler(lazyStream);
        var service = BuildService(handler);

        await using var stream = await service.DownloadFileAsync(FakeItemId, CancellationToken.None);

        Assert.IsNotType<MemoryStream>(stream);
        Assert.IsType<LimitedReadStream>(stream);
    }
}
