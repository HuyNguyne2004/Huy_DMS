namespace CleanArchCqrs.Application.Features.DocumentSubmission.DTOs;

public record FileMetadataDto(
    Guid Id,
    Guid FileEntryId,
    string Author,
    string Title,
    string? OtherTitle,
    int IssueYear,
    int? IssueMonth,
    int? IssueDay,
    string? Keywords,
    string? Abstract,
    string? Description,
    DateTime? CreatedAt = null,
    DateTime? UpdatedAt = null
);

