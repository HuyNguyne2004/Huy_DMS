using CleanArchCqrs.Infrastructure.Services.Storage;
using Google.Apis.Drive.v3;
using Google.Apis.Http;
using Google.Apis.Services;
using Microsoft.Graph;
using Microsoft.Kiota.Abstractions.Authentication;
using Microsoft.Kiota.Http.HttpClientLibrary;
using Moq.Protected;
using System.Net;
using System.Net.Http;
using System.Text;

namespace CleanArchCqrs.Tests.Quota.FolderProvisioning;

/// <summary>
/// T-33: <c>CreateFolderAsync</c> của Google Drive/OneDrive gọi <c>FindFolderIdByNameAsync</c> trước; đã tồn tại
/// → trả Id sẵn có, KHÔNG gọi API tạo mới. Moq (CallBase) override phần gọi API — không gọi mạng thật:
/// constructor chỉ dựng client/credential cục bộ từ cấu hình giả, chưa gửi request nào.
/// </summary>
public class StorageAdapterFolderIdempotencyTests
{
    private const string FakeGoogleConfig =
        "{\"client_id\":\"cid\",\"client_secret\":\"secret\",\"refresh_token\":\"rt\"}";

    private const string FakeOneDriveConfig =
        "{\"client_id\":\"cid\",\"client_secret\":\"secret\",\"tenant_id\":\"00000000-0000-0000-0000-000000000001\"}";

    private const string CreateNew = "CreateNewFolderAsync";

    // ── helpers ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Creates a GoogleDriveStorageService backed by a fake HttpMessageHandler.
    /// The <paramref name="sendAsync"/> callback is called for each outgoing request and should
    /// return an <see cref="HttpResponseMessage"/>.
    /// </summary>
    private static GoogleDriveStorageService MakeGoogleService(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> sendAsync)
    {
        var innerHandler = new FakeDelegatingHandler(sendAsync);
        var configurableHandler = new ConfigurableMessageHandler(innerHandler);
        var httpClient = new ConfigurableHttpClient(configurableHandler);

        // Drive service wired with our fake client — no real network calls.
        var driveService = new DriveService(new BaseClientService.Initializer
        {
            HttpClientFactory = new InjectedHttpClientFactory(httpClient),
            ApplicationName = "test"
        });

        return new GoogleDriveStorageService(driveService);
    }

    /// <summary>
    /// Creates an OneDriveStorageService backed by a fake HttpMessageHandler.
    /// </summary>
    private static OneDriveStorageService MakeOneDriveService(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> sendAsync,
        string driveId = "test-drive-id")
    {
        var innerHandler = new FakeDelegatingHandler(sendAsync);
        var httpClient = GraphClientFactory.Create(finalHandler: innerHandler);
        var adapter = new HttpClientRequestAdapter(new AnonymousAuthenticationProvider(), httpClient: httpClient);
        var graphClient = new GraphServiceClient(adapter);
        return new OneDriveStorageService(graphClient, driveId);
    }

    // ── Google CreateFolder idempotency (existing) ────────────────────────────

    [Theory]
    [InlineData("existing-id", "existing-id", 0)]
    [InlineData(null, "new-id", 1)]
    public async Task GoogleDrive_CreateFolder_FindsBeforeCreating(string? existing, string expected, int createCalls)
    {
        var mock = new Mock<GoogleDriveStorageService>(FakeGoogleConfig) { CallBase = true };
        mock.Setup(s => s.FindFolderIdByNameAsync("ACME", "parent", It.IsAny<CancellationToken>())).ReturnsAsync(existing);
        mock.Protected().Setup<Task<string>>(CreateNew, ItExpr.IsAny<string>(), ItExpr.IsAny<string?>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync("new-id");

        var id = await mock.Object.CreateFolderAsync("ACME", "parent");

        id.Should().Be(expected);
        mock.Verify(s => s.FindFolderIdByNameAsync("ACME", "parent", It.IsAny<CancellationToken>()), Times.Once);
        mock.Protected().Verify<Task<string>>(CreateNew, Times.Exactly(createCalls),
            ItExpr.IsAny<string>(), ItExpr.IsAny<string?>(), ItExpr.IsAny<CancellationToken>());
    }

    [Theory]
    [InlineData("existing-id", "existing-id", 0)]
    [InlineData(null, "new-id", 1)]
    public async Task OneDrive_CreateFolder_FindsBeforeCreating(string? existing, string expected, int createCalls)
    {
        var mock = new Mock<OneDriveStorageService>(FakeOneDriveConfig, null) { CallBase = true };
        mock.Setup(s => s.FindFolderIdByNameAsync("ACME", "parent", It.IsAny<CancellationToken>())).ReturnsAsync(existing);
        mock.Protected().Setup<Task<string>>(CreateNew, ItExpr.IsAny<string>(), ItExpr.IsAny<string?>(), ItExpr.IsAny<CancellationToken>())
            .ReturnsAsync("new-id");

        var id = await mock.Object.CreateFolderAsync("ACME", "parent");

        id.Should().Be(expected);
        mock.Verify(s => s.FindFolderIdByNameAsync("ACME", "parent", It.IsAny<CancellationToken>()), Times.Once);
        mock.Protected().Verify<Task<string>>(CreateNew, Times.Exactly(createCalls),
            ItExpr.IsAny<string>(), ItExpr.IsAny<string?>(), ItExpr.IsAny<CancellationToken>());
    }

    // ── New behavior tests ────────────────────────────────────────────────────

    [Fact]
    public async Task GoogleDrive_DeleteFolder_404_IsSuccess()
    {
        // Arrange: fake handler returns 404 with Google error body
        var sut = MakeGoogleService((req, ct) =>
        {
            var body = """{"error":{"code":404,"message":"File not found.","errors":[{"message":"File not found.","domain":"global","reason":"notFound"}]}}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        });

        // Act + Assert: 404 must NOT throw
        await sut.Invoking(s => s.DeleteFolderAsync("some-folder-id"))
            .Should().NotThrowAsync();
    }

    [Fact]
    public async Task GoogleDrive_MoveItem_SendsAddAndRemoveParents()
    {
        // Track requests
        var requests = new List<(HttpMethod Method, Uri Uri)>();

        var sut = MakeGoogleService((req, ct) =>
        {
            requests.Add((req.Method, req.RequestUri!));

            // GET files/{id}?fields=parents → return parents list
            if (req.Method == HttpMethod.Get)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"parents":["old-parent-id"]}""", Encoding.UTF8, "application/json")
                });
            }

            // PATCH files/{id} → return updated file
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"id":"item-id","parents":["new-parent-id"]}""", Encoding.UTF8, "application/json")
            });
        });

        await sut.MoveItemAsync("item-id", "new-parent-id");

        // One GET (to get parents) and one PATCH (to update)
        requests.Should().HaveCount(2);

        var patchReq = requests.First(r => r.Method == HttpMethod.Patch);
        var query = patchReq.Uri.Query;
        query.Should().Contain("addParents=new-parent-id");
        query.Should().Contain("removeParents=old-parent-id");
    }

    [Fact]
    public async Task GoogleDrive_DeleteFile_404_ReturnsTrue()
    {
        // Arrange: DELETE returns 404
        var sut = MakeGoogleService((req, ct) =>
        {
            var body = """{"error":{"code":404,"message":"File not found.","errors":[{"message":"File not found.","domain":"global","reason":"notFound"}]}}""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        });

        var result = await sut.DeleteFileAsync("file-id");

        result.Should().BeTrue();
    }

    [Fact]
    public async Task OneDrive_MoveItem_PatchesParentReference()
    {
        // Track PATCH body
        string? capturedBody = null;

        var sut = MakeOneDriveService(async (req, ct) =>
        {
            if (req.Method == HttpMethod.Patch)
            {
                capturedBody = req.Content != null ? await req.Content.ReadAsStringAsync(ct) : null;
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"id":"item-id"}""", Encoding.UTF8, "application/json")
            };
        });

        await sut.MoveItemAsync("item-id", "new-parent-id");

        capturedBody.Should().NotBeNull();
        using var doc = System.Text.Json.JsonDocument.Parse(capturedBody!);
        doc.RootElement.GetProperty("parentReference").GetProperty("id").GetString()
            .Should().Be("new-parent-id");
    }

    // ── Inner helper types ────────────────────────────────────────────────────

    /// <summary>Minimal DelegatingHandler backed by a callback.</summary>
    private sealed class FakeDelegatingHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => handler(request, cancellationToken);
    }

    /// <summary>Allows injecting a pre-built ConfigurableHttpClient into DriveService.</summary>
    private sealed class InjectedHttpClientFactory(ConfigurableHttpClient client) : Google.Apis.Http.IHttpClientFactory
    {
        public ConfigurableHttpClient CreateHttpClient(CreateHttpClientArgs args) => client;
    }
}
