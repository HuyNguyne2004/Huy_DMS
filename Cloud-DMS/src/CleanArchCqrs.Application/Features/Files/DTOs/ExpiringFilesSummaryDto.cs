namespace CleanArchCqrs.Application.Features.Files.DTOs;

public record ExpiringFilesSummaryDto(
    int TotalCount,
    long TotalSizeBytes,
    string FormattedTotalSize,
    List<ExpiringFileItemDto> Items,
    int PageNumber,
    int PageSize,
    bool HasMore
);

public record ExpiringFileItemDto(
    Guid Id,
    string Name,
    long SizeBytes,
    string FormattedSize,
    string ContentType,
    DateTime CreatedAt,
    DateTimeOffset ExpiresAt,
    int DaysRemaining,
    Guid OwnerId,
    string OwnerName,
    Guid? DepartmentId,
    string? DepartmentName,
    string? ArchiveKind = null,
    long? OriginalSizeBytes = null
);

