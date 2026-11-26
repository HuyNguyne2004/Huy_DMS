namespace CleanArchCqrs.Application.Features.Files.DTOs;

public record SharedFileItemDto(
    Guid Id,
    Guid TenantId,
    Guid OwnerId,
    string OwnerName,
    string? OwnerEmail,
    Guid? FolderId,
    string Name,
    string ContentType,
    long SizeBytes,
    string ScanStatus,
    Guid? StorageProviderId,
    string? StorageProviderName,
    string? StorageProviderType,
    Guid? DepartmentId,
    string? DepartmentName,
    DateTime CreatedAt,
    DateTime SharedAt,
    DateTime? ExpiresAt,
    string PermissionLevel, // "Viewer", "Editor", "Owner"
    bool CanRead,
    bool CanWrite,
    bool CanDelete, 
    string? ArchiveKind = null, 
    long? OriginalSizeBytes = null,
    string? Title = null,
    string? Author = null,
    string? Abstract = null,
    string? Keywords = null
);

public record SharedFileListDto(
    List<SharedFileItemDto> Items,
    int TotalCount,
    int PageNumber,
    int PageSize,
    bool HasMore = false
);
