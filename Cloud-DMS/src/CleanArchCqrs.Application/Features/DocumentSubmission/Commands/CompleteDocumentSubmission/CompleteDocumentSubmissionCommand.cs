using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.DocumentSubmission.DTOs;
using MediatR;

namespace CleanArchCqrs.Application.Features.DocumentSubmission.Commands.CompleteDocumentSubmission;

/// <summary>
/// Lệnh hoàn tất phiên nộp tài liệu dung lượng lớn (Session-First Architecture).
/// Ghép tệp trên Cloud Storage và kích hoạt bản ghi FileMetadata chính thức.
/// </summary>
public record CompleteDocumentSubmissionCommand(
    Guid SessionId,
    IReadOnlyList<MultipartPart>? Parts = null,
    string? ExternalCloudFileId = null
) : IRequest<Result<DocumentSubmissionResultDto>>;
