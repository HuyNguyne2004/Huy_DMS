using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.DocumentSubmission.DTOs;
using MediatR;

namespace CleanArchCqrs.Application.Features.DocumentSubmission.Commands.UploadDocumentWithMetadata;

/// <summary>
/// Lệnh nộp tài liệu nguyên tử 1 bước (Single-Action Upload with Metadata).
/// Tuân thủ Clean Architecture: Sử dụng System.IO.Stream tại tầng Application.
/// </summary>
public record UploadDocumentWithMetadataCommand : IRequest<Result<DocumentSubmissionResultDto>>
{
    public required Stream FileStream { get; init; }
    public required string FileName { get; init; }
    public required string ContentType { get; init; }
    public required long FileSize { get; init; }
    public required string Title { get; init; }
    public string? OtherTitle { get; init; }
    public required int IssueYear { get; init; }
    public int? IssueMonth { get; init; }
    public int? IssueDay { get; init; }
    public string? Keywords { get; init; }
    public string? Abstract { get; init; }
    public string? Description { get; init; }
    public int? RetentionDays { get; init; }
    public Guid? FolderId { get; init; }
}
