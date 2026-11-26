namespace CleanArchCqrs.Application.Features.Files.DTOs;

/// <summary>
/// Trạng thái phiên upload file lớn, trả về bởi GET upload-sessions/{id} và GET upload-sessions?status=Pending.
/// Không chứa URL resumable — FE lấy URL qua POST upload-sessions/{id}/resume nếu cần.
/// </summary>
public sealed record UploadSessionStatusDto(
    Guid SessionId,
    Guid FileId,
    string FileName,
    long SizeBytes,
    string Status,
    string Protocol,
    int PartSizeBytes,
    int? TotalParts,
    IReadOnlyList<int> CompletedPartNumbers,
    long ReceivedBytes,
    DateTimeOffset ExpiresAt,
    DateTimeOffset AbsoluteExpiresAt,
    Guid? FolderId
);

/// <summary>
/// Kết quả của POST upload-sessions/{id}/resume — trả lại thông tin để FE tiếp tục upload.
/// </summary>
public sealed record ResumeUploadSessionDto(
    string? DirectUploadUrl,
    int PartSizeBytes,
    string Protocol,
    int MaxConcurrency
);
