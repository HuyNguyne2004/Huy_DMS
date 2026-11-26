using CleanArchCqrs.Application.Features.DocumentSubmission.DTOs;
using CleanArchCqrs.Domain.Enums;

namespace CleanArchCqrs.Application.Features.Drive.DTOs;

public sealed record FolderDto(Guid Id, string Name, Guid? ParentFolderId, DriveKind DriveKind, Guid DriveOwnerId, DateTime CreatedAt)
{
    public bool IsPendingHandover { get; init; }
}
public sealed record DriveFileDto(Guid Id, string Name, long SizeBytes, Guid? FolderId, DriveKind DriveKind, Guid DriveOwnerId, DateTime CreatedAt, string? ArchiveKind = null, long? OriginalSizeBytes = null)
{
    /// <summary>Tên tác giả (chủ sở hữu) của tệp — hiển thị trong Kho chung.</summary>
    public string? AuthorName { get; init; }
    /// <summary>True khi tệp được hiển thị trong Kho chung thông qua liên kết chia sẻ (không phải tệp gốc của kho).</summary>
    public bool IsSharedLink { get; init; }
    /// <summary>True khi tệp trong kho cá nhân đã được chia sẻ vào Kho chung của một phòng ban.</summary>
    public bool IsSharedToDepartment { get; init; }
    /// <summary>Trạng thái quét virus của phiên bản hiện tại — FE dùng để hiển thị badge.</summary>
    public string? ScanStatus { get; init; }
    /// <summary>Siêu dữ liệu mô tả tài liệu (chuẩn DSpace tinh gọn: Title, Author, Keywords,...).</summary>
    public FileMetadataDto? Metadata { get; init; }
}
public sealed record BreadcrumbItemDto(Guid Id, string Name);
public sealed record DriveChildrenDto(IReadOnlyList<FolderDto> Folders, IReadOnlyList<DriveFileDto> Files, IReadOnlyList<BreadcrumbItemDto> Breadcrumb)
{
    /// <summary>True khi thư mục hiện tại hoặc một tổ tiên của nó có IsPendingHandover = true.</summary>
    public bool IsReadOnly { get; init; }
}
