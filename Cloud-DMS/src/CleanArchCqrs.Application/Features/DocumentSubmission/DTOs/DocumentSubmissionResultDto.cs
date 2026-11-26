namespace CleanArchCqrs.Application.Features.DocumentSubmission.DTOs;

/// <summary>
/// Kết quả trả về sau khi nộp tài liệu kèm siêu dữ liệu 1 bước thành công.
/// </summary>
public record DocumentSubmissionResultDto(
    Guid DocumentId,
    Guid FileEntryId,
    string Title,
    string Author,
    long SizeBytes,
    string ContentType,
    DateTime CreatedAt,
    DateTimeOffset ExpiresAt,
    int RetentionDays
);

