namespace CleanArchCqrs.Application.Common.Interfaces;

public sealed record MultipartObjectInfo(long SizeBytes, string ContentType);
public sealed record MultipartPart(int Number, string ETag);
public sealed record IncompleteMultipartUpload(string Key, string UploadId, DateTimeOffset StartedAt);
public sealed record UploadProgress(long ReceivedBytes, IReadOnlyList<MultipartPart> Parts, bool IsComplete);
public sealed record ResolvedObject(string ObjectKey, long SizeBytes, string ContentType, string? ProviderHash);

// A service instance owns its provider client and must be disposed by the caller.
public interface IMultipartObjectStorage : IDisposable
{
    Task<string> BeginAsync(string key, string contentType, string? parentFolderId, long sizeBytes, CancellationToken cancellationToken);
    Task<Uri> PresignPartAsync(string key, string uploadId, int partNumber,
        TimeSpan lifetime, string? checksumSha256Base64 = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Tải một phần dữ liệu lên provider TỪ PHÍA SERVER và trả về tổng số byte provider đã
    /// xác nhận nhận được.
    ///
    /// Tồn tại vì đường presign không dùng được với Google Drive trên trình duyệt: phiên
    /// resumable do backend tạo nên Google không cấp quyền CORS cho origin của trang web,
    /// và mọi PUT thẳng từ trình duyệt bị chặn ngay tại chỗ (405 + thiếu
    /// Access-Control-Allow-Origin). Gọi từ server thì không có CORS.
    /// </summary>
    Task<long> UploadPartAsync(string key, string uploadId, Stream content, long offset,
        long contentLength, long totalSize, CancellationToken cancellationToken);
    Task CompleteAsync(string key, string uploadId, IReadOnlyList<MultipartPart> parts,
        CancellationToken cancellationToken);
    Task AbortAsync(string key, string uploadId, CancellationToken cancellationToken);
    Task<MultipartObjectInfo?> InspectAsync(string key, CancellationToken cancellationToken);
    Task<IReadOnlyList<IncompleteMultipartUpload>> ListIncompleteAsync(
        DateTimeOffset startedBefore, CancellationToken cancellationToken);
    Task<UploadProgress> GetProgressAsync(string key, string uploadId, long declaredSize, CancellationToken ct);
    Task<ResolvedObject?> ResolveCompletedAsync(string key, string uploadId, long declaredSize, CancellationToken ct);
}
