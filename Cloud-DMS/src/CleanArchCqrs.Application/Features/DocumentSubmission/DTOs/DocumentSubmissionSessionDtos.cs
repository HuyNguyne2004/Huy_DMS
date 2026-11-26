namespace CleanArchCqrs.Application.Features.DocumentSubmission.DTOs;

/// <summary>
/// DTO chứa siêu dữ liệu của tài liệu phục vụ việc lưu trữ tạm thời trong quy trình Session-First.
/// </summary>
public record DocumentMetadataDto(
    string Title,
    string? OtherTitle,
    int IssueYear,
    int? IssueMonth,
    int? IssueDay,
    string? Author,
    string? Keywords,
    string? Abstract,
    string? Description,
    int RetentionDays,
    Guid? FolderId
);

/// <summary>
/// DTO kết quả khởi tạo phiên nộp tài liệu dung lượng lớn (Session-First).
/// </summary>
public record InitDocumentSubmissionResultDto(
    Guid SessionId,
    Guid FileId,
    string FileName,
    long FileSizeBytes,
    int PartSizeBytes,
    int TotalParts,
    string Protocol,
    string? DirectUploadUrl,
    DateTimeOffset ExpiresAt
);
