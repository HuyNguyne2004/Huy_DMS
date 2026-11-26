using CleanArchCqrs.Application.Common.Interfaces;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Auth.OAuth2.Flows;
using Google.Apis.Auth.OAuth2.Responses;
using Google.Apis.Drive.v3;
using Google.Apis.Http;
using Google.Apis.Services;
using System.Text;
using System.Text.Json;

using System.Net.Http;

namespace CleanArchCqrs.Infrastructure.Services.Storage;

public class GoogleDriveStorageService : IStorageService, IIntentObjectStorage, IRangeObjectStorage, IMultipartObjectStorage
{
    private readonly DriveService _driveService;
    internal DriveService MigrationClient => _driveService;
    private string? _rangeEtag;

    public GoogleDriveStorageService(DriveService driveService) => _driveService = driveService;

    public GoogleDriveStorageService(string credentialJson)
    {
        _driveService = InitializeDriveService(credentialJson);
    }

    private static DriveService InitializeDriveService(string configJson)
    {
        IConfigurableHttpClientInitializer credential;

        try
        {
            using var doc = JsonDocument.Parse(configJson);
            var root = doc.RootElement;

            if (root.TryGetProperty("type", out var typeProp) && typeProp.GetString() == "service_account")
            {
                // Service Account credentials.json
                using var credentialStream = new MemoryStream(Encoding.UTF8.GetBytes(configJson));
                credential = GoogleCredential.FromStream(credentialStream)
                    .CreateScoped(DriveService.Scope.Drive);
            }
            else if (root.TryGetProperty("refresh_token", out var rtProp))
            {
                // OAuth 2.0 User Credential with Refresh Token
                var clientId = root.GetProperty("client_id").GetString()!;
                var clientSecret = root.GetProperty("client_secret").GetString()!;
                var refreshToken = rtProp.GetString()!;

                var tokenResponse = new TokenResponse { RefreshToken = refreshToken };
                var flow = new GoogleAuthorizationCodeFlow(new GoogleAuthorizationCodeFlow.Initializer
                {
                    ClientSecrets = new ClientSecrets
                    {
                        ClientId = clientId,
                        ClientSecret = clientSecret
                    },
                    Scopes = new[] { DriveService.Scope.Drive }
                });

                credential = new UserCredential(flow, "user", tokenResponse);
            }
            else
            {
                // Fallback attempt standard GoogleCredential from a stream to avoid the obsolete FromJson API.
                using var credentialStream = new MemoryStream(Encoding.UTF8.GetBytes(configJson));
                credential = GoogleCredential.FromStream(credentialStream)
                    .CreateScoped(DriveService.Scope.Drive);
            }
        }
        catch (Exception ex)
        {
            throw new ArgumentException($"Invalid Google Drive credentials format: {ex.Message}", ex);
        }

        return new DriveService(new BaseClientService.Initializer
        {
            HttpClientInitializer = credential,
            ApplicationName = "CloudDMS-MultiCloudPool"
        });
    }

    internal Google.Apis.Drive.v3.FilesResource.CreateMediaUpload BuildUploadRequest(Stream stream, string fileName, string contentType, string? parentFolderId)
    {
        var fileMetadata = new Google.Apis.Drive.v3.Data.File
        {
            Name = fileName,
            Parents = !string.IsNullOrEmpty(parentFolderId) ? new List<string> { parentFolderId } : null
        };

        var request = _driveService.Files.Create(fileMetadata, stream, contentType);
        request.Fields = "id, name, size";
        request.SupportsAllDrives = true;
        return request;
    }

    public async Task<string> UploadFileAsync(Stream stream, string fileName, string contentType, string? parentFolderId = null, CancellationToken cancellationToken = default)
    {
        var request = BuildUploadRequest(stream, fileName, contentType, parentFolderId);
        var progress = await request.UploadAsync(cancellationToken);

        if (progress.Status == Google.Apis.Upload.UploadStatus.Failed)
        {
            throw progress.Exception ?? new InvalidOperationException("Failed to upload file to Google Drive.");
        }

        return request.ResponseBody.Id;
    }

    public Task<string> UploadForIntentAsync(Stream stream, Guid intentId, string contentType,
        string? parentFolderId, CancellationToken cancellationToken) =>
        UploadFileAsync(stream, $"dms-legacy-{intentId:N}", contentType, parentFolderId, cancellationToken);

    public async Task<IReadOnlyList<string>> FindIntentObjectsAsync(Guid intentId,
        string? parentFolderId, CancellationToken cancellationToken)
    {
        var name = $"dms-legacy-{intentId:N}";
        var request = _driveService.Files.List();
        request.Q = $"name = '{name}' and trashed = false";
        request.Fields = "nextPageToken, files(id)";
        var ids = new List<string>();
        do
        {
            var response = await request.ExecuteAsync(cancellationToken);
            ids.AddRange(response.Files?.Where(f => !string.IsNullOrEmpty(f.Id)).Select(f => f.Id)
                ?? Array.Empty<string>());
            request.PageToken = response.NextPageToken;
        } while (!string.IsNullOrEmpty(request.PageToken));
        return ids;
    }

    public async Task<Stream> DownloadFileAsync(string storageKey, CancellationToken cancellationToken = default)
    {
        using var request = MediaRequest(storageKey);
        var response = await _driveService.HttpClient.SendAsync(request,
            HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        try
        {
            response.EnsureSuccessStatusCode();
            var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            return new CleanArchCqrs.Infrastructure.Archives.LimitedReadStream(stream,
                response.Content.Headers.ContentLength, response);
        }
        catch { response.Dispose(); throw; }
    }

    private static HttpRequestMessage MediaRequest(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("Missing Drive object ID.");
        var request = new HttpRequestMessage(HttpMethod.Get,
            $"https://www.googleapis.com/drive/v3/files/{Uri.EscapeDataString(key)}?alt=media&supportsAllDrives=true");
        request.Headers.AcceptEncoding.ParseAdd("identity");
        return request;
    }

    public async Task<Stream> OpenRangeAsync(string key, long offset, long length, CancellationToken ct)
    {
        if (offset < 0 || length <= 0 || offset > long.MaxValue - length) throw new ArgumentOutOfRangeException(nameof(offset));
        using var request = MediaRequest(key);
        request.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(offset, offset + length - 1);
        if (_rangeEtag is not null) request.Headers.TryAddWithoutValidation("If-Match", _rangeEtag);
        var response = await _driveService.HttpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        try
        {
            var range = response.Content.Headers.ContentRange;
            if (response.StatusCode != System.Net.HttpStatusCode.PartialContent || range?.Unit != "bytes"
                || range.From != offset || range.To != offset + length - 1
                || response.Content.Headers.ContentLength is long bodyLength && bodyLength != length
                || response.Content.Headers.ContentEncoding.Count != 0)
                throw new InvalidDataException("Drive did not honor the exact byte range; full-object fallback is forbidden.");
            var etag = response.Headers.ETag is { IsWeak: false } strongEtag ? strongEtag.ToString() : null;
            if (_rangeEtag is not null && etag != _rangeEtag) throw new InvalidDataException("Drive object changed during extraction.");
            _rangeEtag ??= etag;
            return new CleanArchCqrs.Infrastructure.Archives.LimitedReadStream(
                await response.Content.ReadAsStreamAsync(ct), length, response);
        }
        catch { response.Dispose(); throw; }
    }

    public async Task<bool> DeleteFileAsync(string storageKey, CancellationToken cancellationToken = default)
    {
        try
        {
            var request = _driveService.Files.Delete(storageKey);
            // Files.Create dat SupportsAllDrives = true, nen file co the nam trong shared drive.
            // Delete thieu co nay thi Google tra 404 cho dung file do — va 404 o duoi duoc coi la
            // "da xoa", nghia la he thong ghi nhan da giai phong dung luong cho mot file con
            // nguyen tren Drive. Phai dat giong luc tao.
            request.SupportsAllDrives = true;
            await request.ExecuteAsync(cancellationToken);
            return true;
        }
        catch (Google.GoogleApiException ex) when (ex.HttpStatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return true; // 404 = already deleted, treat as success
        }
        // Khong con `catch { return false; }`: no bien 403 insufficientFilePermissions, 401 het
        // han token va loi mang thanh cung mot gia tri, roi tang tren ném
        // IOException("PHYSICAL_DELETE_UNCONFIRMED") — outbox retry den khi Failed ma khong con
        // dau vet nao ve ly do. Nguoi goi best-effort tu bat exception cua minh.
    }

    public async Task<StorageQuotaDto> GetProviderQuotaAsync(CancellationToken cancellationToken = default)
    {
        var request = _driveService.About.Get();
        // Xin luon `user`: cung mot request, va no la cach duy nhat biet provider nay thuoc Drive
        // cua tai khoan nao — config bi ma hoa nen khong doc nguoc ra duoc.
        request.Fields = "storageQuota,user";
        var about = await request.ExecuteAsync(cancellationToken);

        long rawLimit = about.StorageQuota?.Limit ?? 0L;
        // Service Account trên Google trả về Limit = 0. Tự động fallback về 15 GB tiêu chuẩn của Google Drive
        long total = rawLimit > 0 ? rawLimit : (15L * 1024 * 1024 * 1024);
        long used = about.StorageQuota?.Usage ?? 0L;
        long available = Math.Max(0, total - used);

        return new StorageQuotaDto(total, used, available, about.User?.EmailAddress);
    }

    private const string FolderMimeType = "application/vnd.google-apps.folder";

    /// <summary>
    /// T-33: idempotent — tìm folder cùng tên trong cùng thư mục cha trước, chỉ tạo mới khi chưa có.
    /// </summary>
    public async Task<string> CreateFolderAsync(string folderName, string? parentFolderId = null, CancellationToken cancellationToken = default)
    {
        var existingId = await FindFolderIdByNameAsync(folderName, parentFolderId, cancellationToken);
        if (!string.IsNullOrEmpty(existingId))
        {
            return existingId;
        }

        return await CreateNewFolderAsync(folderName, parentFolderId, cancellationToken);
    }

    public virtual async Task<string?> FindFolderIdByNameAsync(string folderName, string? parentFolderId = null, CancellationToken cancellationToken = default)
    {
        // Drive query: escape '\' và '\'' trong literal chuỗi. Không có parent → 'root' (My Drive), cùng nơi
        // Files.Create đặt folder khi Parents = null.
        var parent = string.IsNullOrEmpty(parentFolderId) ? "root" : parentFolderId;
        var request = _driveService.Files.List();
        request.Q = $"name = '{EscapeQueryLiteral(folderName)}' and '{EscapeQueryLiteral(parent)}' in parents " +
                    $"and mimeType = '{FolderMimeType}' and trashed = false";
        request.Fields = "files(id)";
        request.PageSize = 1;
        request.SupportsAllDrives = true;
        request.IncludeItemsFromAllDrives = true;

        var response = await request.ExecuteAsync(cancellationToken);
        return response.Files?.FirstOrDefault(f => !string.IsNullOrEmpty(f.Id))?.Id;
    }

    private static string EscapeQueryLiteral(string value) =>
        value.Replace("\\", "\\\\").Replace("'", "\\'");

    protected virtual async Task<string> CreateNewFolderAsync(string folderName, string? parentFolderId, CancellationToken cancellationToken)
    {
        var folderMetadata = new Google.Apis.Drive.v3.Data.File
        {
            Name = folderName,
            MimeType = FolderMimeType,
            Parents = !string.IsNullOrEmpty(parentFolderId) ? new List<string> { parentFolderId } : null
        };

        var request = _driveService.Files.Create(folderMetadata);
        request.Fields = "id";
        request.SupportsAllDrives = true;
        var folder = await request.ExecuteAsync(cancellationToken);

        return folder.Id;
    }

    public async Task<string> CreateResumableSessionAsync(string fileName, long sizeBytes, string contentType, string? parentFolderId = null, CancellationToken cancellationToken = default)
    {
        var requestUri = "https://www.googleapis.com/upload/drive/v3/files?uploadType=resumable";
        using var request = new HttpRequestMessage(HttpMethod.Post, requestUri);

        if (!string.IsNullOrWhiteSpace(contentType))
        {
            request.Headers.TryAddWithoutValidation("X-Upload-Content-Type", contentType);
        }

        if (sizeBytes > 0)
        {
            request.Headers.TryAddWithoutValidation("X-Upload-Content-Length", sizeBytes.ToString());
        }

        var metadata = new Dictionary<string, object>
        {
            ["name"] = fileName
        };

        if (!string.IsNullOrEmpty(parentFolderId) && parentFolderId != "root")
        {
            metadata["parents"] = new[] { parentFolderId };
        }

        var jsonBody = JsonSerializer.Serialize(metadata);
        request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");

        var response = await _driveService.HttpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();

        var location = response.Headers.Location?.ToString();
        if (string.IsNullOrEmpty(location))
        {
            throw new InvalidOperationException("Google Drive did not return a resumable session URI.");
        }

        return location;
    }

    public async Task<string> BeginAsync(string key, string contentType, string? parentFolderId, long sizeBytes, CancellationToken cancellationToken)
    {
        return await CreateResumableSessionAsync(key, sizeBytes, contentType, parentFolderId, cancellationToken);
    }

    public Task<Uri> PresignPartAsync(string key, string uploadId, int partNumber,
        TimeSpan lifetime, string? checksumSha256Base64 = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new Uri(uploadId));
    }

    public async Task<long> UploadPartAsync(string key, string uploadId, Stream content, long offset,
        long contentLength, long totalSize, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(uploadId, UriKind.Absolute, out var uri))
            throw new InvalidOperationException("RESUMABLE_SESSION_INVALID");
        if (contentLength <= 0 || offset < 0 || totalSize <= 0 || offset + contentLength > totalSize)
            throw new ArgumentOutOfRangeException(nameof(contentLength), "RESUMABLE_RANGE_INVALID");

        using var request = new HttpRequestMessage(HttpMethod.Put, uri);
        var body = new StreamContent(content);
        body.Headers.ContentLength = contentLength;
        body.Headers.ContentRange =
            new System.Net.Http.Headers.ContentRangeHeaderValue(offset, offset + contentLength - 1, totalSize);
        request.Content = body;

        using var response = await _driveService.HttpClient.SendAsync(
            request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

        // 308 "Resume Incomplete" là phản hồi THÀNH CÔNG cho phần không phải phần cuối.
        // Tin vào header Range mà Google trả về chứ không giả định cả phần đã được nhận.
        if ((int)response.StatusCode == 308)
        {
            if (response.Headers.TryGetValues("Range", out var values))
            {
                var match = System.Text.RegularExpressions.Regex.Match(
                    values.FirstOrDefault() ?? string.Empty, @"bytes=0-(\d+)");
                if (match.Success && long.TryParse(match.Groups[1].Value, out var end)) return end + 1;
            }
            return offset + contentLength;
        }

        if (response.IsSuccessStatusCode) return totalSize;
        throw new InvalidOperationException($"RESUMABLE_PART_FAILED:{(int)response.StatusCode}");
    }

    public Task CompleteAsync(string key, string uploadId, IReadOnlyList<MultipartPart> parts,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    public async Task AbortAsync(string key, string uploadId, CancellationToken cancellationToken)
    {
        if (Uri.TryCreate(uploadId, UriKind.Absolute, out var uri))
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Delete, uri);
                await _driveService.HttpClient.SendAsync(request, cancellationToken);
            }
            catch
            {
                // Best effort cleanup
            }
        }
        else
        {
            await DeleteFileAsync(key, cancellationToken);
        }
    }

    public async Task<MultipartObjectInfo?> InspectAsync(string key, CancellationToken cancellationToken)
    {
        try
        {
            var request = _driveService.Files.Get(key);
            request.Fields = "id, size, mimeType, trashed";
            var file = await request.ExecuteAsync(cancellationToken);
            if (file == null || file.Trashed == true)
            {
                return null;
            }

            return new MultipartObjectInfo(file.Size ?? 0L, file.MimeType ?? "application/octet-stream");
        }
        catch (Google.GoogleApiException ex) when (ex.HttpStatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public Task<IReadOnlyList<IncompleteMultipartUpload>> ListIncompleteAsync(
        DateTimeOffset startedBefore, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<IncompleteMultipartUpload>>(Array.Empty<IncompleteMultipartUpload>());
    }

    public async Task<UploadProgress> GetProgressAsync(string key, string uploadId, long declaredSize, CancellationToken ct)
    {
        // For Google Drive resumable sessions: PUT empty body with Content-Range: bytes */{declaredSize}
        if (!Uri.TryCreate(uploadId, UriKind.Absolute, out var uri))
            return new UploadProgress(0, Array.Empty<MultipartPart>(), false);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Put, uri);
            request.Content = new ByteArrayContent(Array.Empty<byte>());
            request.Content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(declaredSize);
            var response = await _driveService.HttpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if ((int)response.StatusCode == 308) // Resume Incomplete
            {
                if (response.Headers.TryGetValues("Range", out var rangeValues))
                {
                    var rangeStr = rangeValues.FirstOrDefault() ?? "";
                    // Range: bytes=0-{lastByte}
                    var eqIdx = rangeStr.IndexOf('=');
                    var dashIdx = rangeStr.LastIndexOf('-');
                    if (eqIdx >= 0 && dashIdx > eqIdx && long.TryParse(rangeStr[(dashIdx + 1)..], out var lastByte))
                        return new UploadProgress(lastByte + 1, Array.Empty<MultipartPart>(), false);
                }
                return new UploadProgress(0, Array.Empty<MultipartPart>(), false);
            }
            if (response.StatusCode is System.Net.HttpStatusCode.OK or System.Net.HttpStatusCode.Created)
                return new UploadProgress(declaredSize, Array.Empty<MultipartPart>(), true);
            return new UploadProgress(0, Array.Empty<MultipartPart>(), false);
        }
        catch
        {
            return new UploadProgress(0, Array.Empty<MultipartPart>(), false);
        }
    }

    public async Task<ResolvedObject?> ResolveCompletedAsync(string key, string uploadId, long declaredSize, CancellationToken ct)
    {
        // For Google Drive resumable sessions: same PUT request to check if completed
        if (!Uri.TryCreate(uploadId, UriKind.Absolute, out var uri))
            return null;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Put, uri);
            request.Content = new ByteArrayContent(Array.Empty<byte>());
            request.Content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(declaredSize);
            var response = await _driveService.HttpClient.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct);
            if (response.StatusCode is System.Net.HttpStatusCode.OK or System.Net.HttpStatusCode.Created)
            {
                var body = await response.Content.ReadAsStringAsync(ct);
                using var doc = JsonDocument.Parse(body);
                var root = doc.RootElement;
                var fileId = root.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                var size = root.TryGetProperty("size", out var sizeEl) ? sizeEl.GetInt64() : declaredSize;
                var mimeType = root.TryGetProperty("mimeType", out var mimeEl) ? mimeEl.GetString() : "application/octet-stream";
                var md5 = root.TryGetProperty("md5Checksum", out var md5El) ? md5El.GetString() : null;
                if (fileId is null) return null;
                return new ResolvedObject(fileId, size, mimeType ?? "application/octet-stream", md5);
            }
            return null;
        }
        catch
        {
            return null;
        }
    }

    public async Task MoveItemAsync(string itemId, string newParentFolderId, CancellationToken cancellationToken = default)
    {
        // Get current parents
        var getRequest = _driveService.Files.Get(itemId);
        getRequest.Fields = "parents";
        var file = await getRequest.ExecuteAsync(cancellationToken);
        var oldParents = string.Join(",", file.Parents ?? new List<string>());

        // Move by updating parents
        var updateRequest = _driveService.Files.Update(new Google.Apis.Drive.v3.Data.File(), itemId);
        updateRequest.AddParents = newParentFolderId;
        if (!string.IsNullOrEmpty(oldParents))
        {
            updateRequest.RemoveParents = oldParents;
        }
        updateRequest.Fields = "id, parents";
        await updateRequest.ExecuteAsync(cancellationToken);
    }

    public async Task DeleteFolderAsync(string folderId, CancellationToken cancellationToken = default)
    {
        try
        {
            await _driveService.Files.Delete(folderId).ExecuteAsync(cancellationToken);
        }
        catch (Google.GoogleApiException ex) when (ex.HttpStatusCode == System.Net.HttpStatusCode.NotFound)
        {
            // 404 = folder already gone, treat as success
        }
    }

    public void Dispose()
    {
        _driveService.Dispose();
        GC.SuppressFinalize(this);
    }
}

