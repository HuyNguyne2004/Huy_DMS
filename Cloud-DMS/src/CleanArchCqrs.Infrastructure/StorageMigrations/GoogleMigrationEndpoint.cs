using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Infrastructure.Archives;
using CleanArchCqrs.Infrastructure.Services.Storage;
using Google.Apis.Drive.v3;

namespace CleanArchCqrs.Infrastructure.StorageMigrations;

public sealed class StorageMigrationEndpointFactory(IStorageServiceFactory factory) : IStorageMigrationEndpointFactory
{
    public IReadOnlyList<StorageMigrationPair> SupportedPairs => [new("GoogleDrive", "GoogleDrive")];
    public bool Supports(StorageProviderType a, StorageProviderType b) => a == StorageProviderType.GoogleDrive && b == StorageProviderType.GoogleDrive;
    public IStorageMigrationEndpoint Create(StorageProvider p) => p.Type == StorageProviderType.GoogleDrive
        && factory.CreateService(p) is GoogleDriveStorageService drive
        ? new GoogleMigrationEndpoint(drive.MigrationClient, p.RootFolderId) : throw new StorageMigrationException("UNSUPPORTED_MIGRATION_PAIR");
}

public sealed class GoogleMigrationEndpoint(DriveService drive, string? root) : IStorageMigrationEndpoint
{
    public async Task<StorageMigrationIdentity> IdentityAsync(CancellationToken ct)
    {
        var about = drive.About.Get(); about.Fields = "user(permissionId)";
        var account = (await about.ExecuteAsync(ct)).User?.PermissionId;
        var request = drive.Files.Get(string.IsNullOrEmpty(root) ? "root" : root);
        request.SupportsAllDrives = true; request.Fields = "id,mimeType,capabilities(canAddChildren)";
        var folder = await request.ExecuteAsync(ct);
        if (string.IsNullOrEmpty(account) || folder.MimeType != "application/vnd.google-apps.folder")
            throw new StorageMigrationException("INVALID_STORAGE_IDENTITY");
        var permissionRequest = drive.Permissions.List(folder.Id); permissionRequest.SupportsAllDrives = true;
        permissionRequest.Fields = "nextPageToken,permissions(type)"; permissionRequest.PageSize = 100;
        do
        {
            var page = await permissionRequest.ExecuteAsync(ct);
            if (page.Permissions.Any(p => p.Type is "anyone" or "domain")) throw new StorageMigrationException("PUBLIC_STORAGE_ROOT");
            permissionRequest.PageToken = page.NextPageToken;
        } while (!string.IsNullOrEmpty(permissionRequest.PageToken));
        return new("GoogleDrive", account, folder.Id);
    }
    public async Task<IReadOnlyList<string>> RootPathAsync(CancellationToken ct)
    {
        var result = new List<string>(); string? key = string.IsNullOrEmpty(root) ? "root" : root;
        while (key is not null)
        {
            var request = drive.Files.Get(key); request.SupportsAllDrives = true; request.Fields = "id,parents";
            var folder = await request.ExecuteAsync(ct);
            if (result.Contains(folder.Id) || result.Count >= 128) throw new StorageMigrationException("INVALID_STORAGE_ROOT_TREE");
            result.Add(folder.Id); key = folder.Parents?.SingleOrDefault();
        }
        return result;
    }
    public async Task<MigrationObject> InspectAsync(string key, CancellationToken ct)
    {
        var request = drive.Files.Get(key); request.SupportsAllDrives = true;
        request.Fields = "id,size,mimeType,version,sha256Checksum,trashed";
        Google.Apis.Drive.v3.Data.File f;
        try { f = await request.ExecuteAsync(ct); }
        catch (Google.GoogleApiException e) when (e.HttpStatusCode == HttpStatusCode.NotFound) { throw new StorageMigrationObjectNotFoundException(); }
        if (f.Trashed == true || f.Size is null || f.MimeType.StartsWith("application/vnd.google-apps."))
            throw new StorageMigrationException("UNSUPPORTED_SOURCE_OBJECT");
        return new(key, f.Size.Value, f.MimeType, f.Version?.ToString() ?? throw new InvalidDataException("Missing object version."), f.Sha256Checksum);
    }
    public async Task<Stream> ReadAsync(string key, string fingerprint, long offset, long length, CancellationToken ct)
    {
        if ((await InspectAsync(key, ct)).Fingerprint != fingerprint) throw new StorageMigrationException("SOURCE_CHANGED");
        if (length == 0) return new MemoryStream();
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"https://www.googleapis.com/drive/v3/files/{Uri.EscapeDataString(key)}?alt=media&supportsAllDrives=true");
        request.Headers.Range = new RangeHeaderValue(offset, checked(offset + length - 1));
        request.Headers.AcceptEncoding.ParseAdd("identity");
        var response = await drive.HttpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        var range = response.Content.Headers.ContentRange;
        if (response.StatusCode != HttpStatusCode.PartialContent || range?.Unit != "bytes" || range.From != offset || range.To != offset + length - 1
            || response.Content.Headers.ContentLength is long bodyLength && bodyLength != length
            || response.Content.Headers.ContentEncoding.Count != 0)
        { response.Dispose(); throw new StorageMigrationException("INVALID_SOURCE_RANGE"); }
        return new LimitedReadStream(await response.Content.ReadAsStreamAsync(ct), length, response);
    }
    public async Task<string> PrepareAsync(Guid itemId, string? parent, string mime, long size, CancellationToken ct)
    {
        var request = drive.Files.GenerateIds(); request.Count = 1; request.Space = "drive"; request.Type = "files";
        return (await request.ExecuteAsync(ct)).Ids.Single();
    }
    public async Task<string> BeginAsync(string key, string? parent, string mime, long size, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post,
            "https://www.googleapis.com/upload/drive/v3/files?uploadType=resumable&supportsAllDrives=true");
        request.Content = new StringContent(JsonSerializer.Serialize(new { id = key, name = "dms-migration-" + key,
            parents = new[] { string.IsNullOrEmpty(parent) ? root ?? "root" : parent } }), Encoding.UTF8, "application/json");
        request.Headers.TryAddWithoutValidation("X-Upload-Content-Type", mime);
        request.Headers.TryAddWithoutValidation("X-Upload-Content-Length", size.ToString(System.Globalization.CultureInfo.InvariantCulture));
        using var response = await drive.HttpClient.SendAsync(request, ct); response.EnsureSuccessStatusCode();
        var session = response.Headers.Location?.AbsoluteUri ?? throw new StorageMigrationException("UPLOAD_SESSION_MISSING");
        ValidateSession(session); return session;
    }
    private static void ValidateSession(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var u) || u.Scheme != "https" || u.Host != "www.googleapis.com" || u.Port != 443
            || !u.AbsolutePath.StartsWith("/upload/drive/", StringComparison.Ordinal) || !string.IsNullOrEmpty(u.Fragment)
            || !string.IsNullOrEmpty(u.UserInfo)) throw new StorageMigrationException("INVALID_UPLOAD_SESSION");
    }
    public async Task<long> OffsetAsync(string session, long size, CancellationToken ct)
    {
        ValidateSession(session);
        using var request = new HttpRequestMessage(HttpMethod.Put, session) { Content = new ByteArrayContent([]) };
        request.Content.Headers.TryAddWithoutValidation("Content-Range", $"bytes */{size}");
        using var response = await drive.HttpClient.SendAsync(request, ct);
        return Offset(response, size);
    }
    public async Task<long> PutAsync(string session, long offset, long total, byte[] bytes, int count, CancellationToken ct)
    {
        ValidateSession(session);
        using var request = new HttpRequestMessage(HttpMethod.Put, session) { Content = new ByteArrayContent(bytes, 0, count) };
        request.Content.Headers.TryAddWithoutValidation("Content-Range", total == 0 ? "bytes */0" : $"bytes {offset}-{offset + count - 1}/{total}");
        using var response = await drive.HttpClient.SendAsync(request, ct);
        return Offset(response, total);
    }
    private static long Offset(HttpResponseMessage response, long total)
    {
        if (response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created) return total;
        if ((int)response.StatusCode == 308)
        {
            if (!response.Headers.TryGetValues("Range", out var values)) return 0;
            var range = values.Single().Split('-');
            return long.Parse(range[^1], System.Globalization.CultureInfo.InvariantCulture) + 1;
        }
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone) throw new StorageMigrationException("UPLOAD_SESSION_EXPIRED");
        response.EnsureSuccessStatusCode(); throw new StorageMigrationException("INVALID_UPLOAD_RESPONSE");
    }
    public async Task DeleteAsync(string key, CancellationToken ct)
    {
        try { var request = drive.Files.Delete(key); request.SupportsAllDrives = true; await request.ExecuteAsync(ct); }
        catch (Google.GoogleApiException e) when (e.HttpStatusCode == HttpStatusCode.NotFound) { }
    }
    public async Task AbortAsync(string session, CancellationToken ct)
    {
        ValidateSession(session);
        using var request = new HttpRequestMessage(HttpMethod.Delete, session);
        using var response = await drive.HttpClient.SendAsync(request, ct);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone || (int)response.StatusCode == 499) return;
        response.EnsureSuccessStatusCode();
    }
    public async Task<bool> DeleteEmptyFolderAsync(string key, CancellationToken ct)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(key, "^[a-zA-Z0-9_-]+$")) throw new StorageMigrationException("INVALID_FOLDER_REFERENCE");
        try
        {
            var metadata = drive.Files.Get(key); metadata.SupportsAllDrives = true; metadata.Fields = "mimeType";
            if ((await metadata.ExecuteAsync(ct)).MimeType != "application/vnd.google-apps.folder") throw new StorageMigrationException("INVALID_FOLDER_REFERENCE");
            var children = drive.Files.List(); children.Q = $"'{key}' in parents"; children.PageSize = 1;
            children.SupportsAllDrives = true; children.IncludeItemsFromAllDrives = true; children.Fields = "files(id)";
            if ((await children.ExecuteAsync(ct)).Files.Count != 0) return false;
            await DeleteAsync(key, ct); return true;
        }
        catch (Google.GoogleApiException e) when (e.HttpStatusCode == HttpStatusCode.NotFound) { return true; }
    }
    public void Dispose() => drive.Dispose();
}
