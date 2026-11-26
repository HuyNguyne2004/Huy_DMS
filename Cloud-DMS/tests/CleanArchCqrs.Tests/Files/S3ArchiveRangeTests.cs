using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using CleanArchCqrs.Infrastructure.Services.Storage;

namespace CleanArchCqrs.Tests.Files;

public class S3ArchiveRangeTests
{
    [Theory]
    [InlineData("valid")]
    [InlineData("ignored")]
    [InlineData("wrong-offset")]
    [InlineData("encoded")]
    [InlineData("changed")]
    public async Task EnforcesExactRangesAndStableIdentityWithoutFullGet(string mode)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var endpoint = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}";
        using var storage = new S3StorageService(JsonSerializer.Serialize(new
        {
            Endpoint = endpoint, Bucket = "test", Region = "us-east-1", AccessKey = "test-only",
            SecretKey = "test-only", CapacityBytes = 1000
        }));
        var requests = new List<string>();
        var serving = Task.Run(async () =>
        {
            for (var i = 0; i < (mode is "valid" or "changed" ? 2 : 1); i++)
            {
                using var client = await listener.AcceptTcpClientAsync(timeout.Token);
                await using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
                var headers = new List<string>();
                while (await reader.ReadLineAsync(timeout.Token) is { Length: > 0 } line) headers.Add(line);
                var request = string.Join('\n', headers); requests.Add(request);
                Assert.Contains("Range: bytes=10-14", request, StringComparison.OrdinalIgnoreCase);
                if (i == 1) Assert.Contains("If-Match: \"first\"", request, StringComparison.OrdinalIgnoreCase);
                var status = mode == "ignored" ? "200 OK" : "206 Partial Content";
                var etag = i == 1 && mode == "changed" ? "changed" : "first";
                var range = mode == "wrong-offset" ? "0-4" : "10-14";
                var encoding = mode == "encoded" ? "Content-Encoding: gzip\r\n" : "";
                var response = $"HTTP/1.1 {status}\r\nContent-Length: 5\r\nContent-Range: bytes {range}/100\r\nETag: \"{etag}\"\r\n{encoding}Connection: close\r\n\r\nhello";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(response), timeout.Token);
            }
        }, timeout.Token);
        if (mode is "valid" or "changed")
        {
            await using (var first = await storage.OpenRangeAsync("object", 10, 5, timeout.Token))
            {
                using var reader = new StreamReader(first);
                Assert.Equal("hello", await reader.ReadToEndAsync(timeout.Token));
            }
            if (mode == "changed")
                await Assert.ThrowsAsync<InvalidDataException>(() => storage.OpenRangeAsync("object", 10, 5, timeout.Token));
            else
                await using (var second = await storage.OpenRangeAsync("object", 10, 5, timeout.Token))
                    await second.CopyToAsync(Stream.Null, timeout.Token);
        }
        else
            await Assert.ThrowsAsync<InvalidDataException>(() => storage.OpenRangeAsync("object", 10, 5, timeout.Token));
        await serving;
        Assert.Equal(mode is "valid" or "changed" ? 2 : 1, requests.Count);
    }
}
