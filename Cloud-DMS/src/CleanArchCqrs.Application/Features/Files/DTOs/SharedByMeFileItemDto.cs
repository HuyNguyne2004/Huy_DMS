namespace CleanArchCqrs.Application.Features.Files.DTOs;

public record SharedByMeRecipientDto(
    Guid RecipientId,
    string Name,
    string Email,
    string Role,
    DateTime? ExpiresAt,
    DateTime SharedAt
);

public record SharedByMeFileItemDto(
    Guid Id,
    Guid TenantId,
    string Name,
    string ContentType,
    long SizeBytes,
    string ScanStatus,
    Guid? StorageProviderId,
    string? StorageProviderName,
    Guid? DepartmentId,
    string? DepartmentName,
    DateTime CreatedAt,
    DateTime? UpdatedAt,
    string? ArchiveKind,
    long? OriginalSizeBytes,
    string? Title,
    string? Author,
    int TotalRecipients,
    DateTime LatestSharedAt,
    List<SharedByMeRecipientDto> Recipients
);

public record SharedByMeFileListDto(
    List<SharedByMeFileItemDto> Items,
    int TotalCount,
    int PageNumber,
    int PageSize,
    bool HasMore = false
);
