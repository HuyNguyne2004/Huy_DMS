namespace CleanArchCqrs.Application.Features.DocumentSubmission.DTOs;

/// <summary>
/// Chi tiết tài liệu đầy đủ bao gồm thông số tệp tin vật lý và toàn bộ siêu dữ liệu mô tả.
/// </summary>
public record DocumentDetailsDto(
    Guid FileId,
    string Name,
    long SizeBytes,
    string ContentType,
    string? Hash,
    DateTime CreatedAt,
    DateTimeOffset? ExpiresAt,
    Guid OwnerId,
    string? OwnerName,
    Guid? MetadataId,
    string? Author,
    string? Title,
    string? OtherTitle,
    int? IssueYear,
    int? IssueMonth,
    int? IssueDay,
    string? Keywords,
    string? Abstract,
    string? Description,
    FileMetadataDto? Metadata = null,
    int? DaysRemaining = null,
    DateTime? UpdatedAt = null,
    string? FolderName = null,
    string? StorageProviderName = null,
    string? OwnerEmail = null,
    string? DriveKind = null,
    long? OriginalSizeBytes = null,
    string? ArchiveKind = null
);

