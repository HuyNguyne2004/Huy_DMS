using CleanArchCqrs.Application.Features.DocumentSubmission.DTOs;

namespace CleanArchCqrs.Application.Features.Users.DTOs;

public record UserFileItemDto(
    Guid Id,
    Guid TenantId,
    Guid OwnerId,
    string OwnerName,
    string OwnerEmail,
    Guid? FolderId,
    string Name,
    string ContentType,
    long SizeBytes,
    string? Hash,
    string ScanStatus,
    Guid? StorageProviderId,
    string? StorageProviderName,
    string? StorageProviderType,
    DateTime CreatedAt,
    DateTime? UpdatedAt,
    Guid? DepartmentId = null,
    string? DepartmentName = null,
    bool IsShared = false,
    bool IsStarred = false, string? ArchiveKind = null, long? OriginalSizeBytes = null,
    FileMetadataDto? Metadata = null
);

public record MyFilesResultDto(
    List<UserFileItemDto> Items,
    int TotalCount,
    int PageNumber,
    int PageSize,
    bool HasMore
);
