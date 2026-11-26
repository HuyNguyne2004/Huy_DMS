namespace CleanArchCqrs.Application.Features.DocumentSubmission.DTOs;

/// <summary>
/// Kết quả sau khi thay thế tệp mới thành công cho tài liệu.
/// </summary>
public record DocumentFileReplacedDto(
    Guid FileId,
    string NewFileName,
    long NewSizeBytes,
    string NewHash,
    DateTimeOffset ReplacedAt
);

