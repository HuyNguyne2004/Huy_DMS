using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.DocumentSubmission.DTOs;
using MediatR;

namespace CleanArchCqrs.Application.Features.DocumentSubmission.Commands.InitDocumentSubmission;

/// <summary>
/// Lệnh khởi tạo phiên nộp tài liệu dung lượng lớn (Session-First Architecture).
/// Kiểm tra hợp lệ siêu dữ liệu (Fail-Fast) trước khi cấp phiên upload.
/// </summary>
public record InitDocumentSubmissionCommand : IRequest<Result<InitDocumentSubmissionResultDto>>
{
    public required string FileName { get; init; }
    public required long FileSize { get; init; }
    public string? ContentType { get; init; }
    public required DocumentMetadataDto Metadata { get; init; }
}
