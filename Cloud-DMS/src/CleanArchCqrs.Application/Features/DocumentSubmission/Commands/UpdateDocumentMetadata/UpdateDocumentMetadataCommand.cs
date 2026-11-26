using CleanArchCqrs.Application.Common.Models;
using MediatR;

namespace CleanArchCqrs.Application.Features.DocumentSubmission.Commands.UpdateDocumentMetadata;

/// <summary>
/// Lệnh cập nhật thông tin siêu dữ liệu tài liệu (giữ nguyên 100% tệp vật lý trên Cloud Storage).
/// </summary>
public record UpdateDocumentMetadataCommand(
    Guid FileId,
    string Title,
    string? OtherTitle,
    int IssueYear,
    int? IssueMonth,
    int? IssueDay,
    string? Keywords,
    string? Abstract,
    string? Description
) : IRequest<Result<Unit>>;

