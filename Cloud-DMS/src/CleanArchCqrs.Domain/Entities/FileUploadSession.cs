using CleanArchCqrs.Domain.Common;
using CleanArchCqrs.Domain.Enums;

namespace CleanArchCqrs.Domain.Entities;

public class FileUploadSession : BaseEntity
{
    public Guid TenantId { get; set; }
    public Guid FileId { get; set; }
    public Guid UserId { get; set; }
    public Guid QuotaUserId { get; set; }
    public long DocumentVersion { get; set; }
    public Guid ProviderId { get; set; }
    public string ObjectKey { get; set; } = string.Empty;
    public string MultipartUploadId { get; set; } = string.Empty;
    public string FileName { get; set; } = string.Empty;
    public string ContentType { get; set; } = "application/octet-stream";
    public Guid? FolderId { get; set; }
    public Guid? DepartmentId { get; set; }
    public long? PreviousDocumentVersion { get; set; }
    public string IdempotencyKey { get; set; } = string.Empty;
    public string RequestHash { get; set; } = string.Empty;
    public string? CompletionManifestHash { get; set; }
    public FileUploadStatus Status { get; set; } = FileUploadStatus.Pending;
    public long ReservedBytes { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? StorageCleanedAt { get; set; }
    public DateTimeOffset? CompletionLeaseExpiresAt { get; set; }
    public Guid? CompletionOwnerId { get; set; }
    public long PreviousSizeBytes { get; set; }
    public Guid? PreviousProviderId { get; set; }
    public long QuotaReservedBytes { get; set; }
    public long ProviderReservedBytes { get; set; }

    /// <summary>ID phân bổ hạn mức liên kết với phiên upload này.</summary>
    public Guid? QuotaAllocationId { get; set; }

    // --- Large file transfer fields (spec 5.8) ---

    /// <summary>Phiên này thuộc luồng file lớn (> LargeFileThresholdBytes).</summary>
    public bool IsLargeFile { get; set; }

    /// <summary>Kích thước mỗi phần upload (bytes).</summary>
    public int PartSizeBytes { get; set; }

    /// <summary>Tổng số phần upload.</summary>
    public int TotalParts { get; set; }

    /// <summary>Thời điểm hoạt động cuối cùng của phiên (dùng cho idle timeout).</summary>
    public DateTimeOffset LastActivityAt { get; set; }

    /// <summary>Thời điểm hết hạn tuyệt đối của phiên (SessionMaxLifetime).</summary>
    public DateTimeOffset AbsoluteExpiresAt { get; set; }

    /// <summary>Thời điểm URL resumable trên nhà cung cấp hết hạn (Google/OneDrive).</summary>
    public DateTimeOffset? ProviderSessionExpiresAt { get; set; }

    /// <summary>Thuật toán checksum được dùng (ví dụ: "SHA256", "MD5"). Null nếu không dùng.</summary>
    public string? ChecksumAlgorithm { get; set; }

    /// <summary>Số bytes đã upload theo báo cáo của nhà cung cấp.</summary>
    public long ReportedUploadedBytes { get; set; }

    /// <summary>
    /// Lưu tạm JSON siêu dữ liệu hồ sơ tài liệu (Title, Author, IssueYear...) 
    /// trong quy trình nộp tài liệu Session-First. Sẽ được tự động kích hoạt thành FileMetadata khi hoàn tất.
    /// </summary>
    public string? PendingMetadataJson { get; set; }
}
