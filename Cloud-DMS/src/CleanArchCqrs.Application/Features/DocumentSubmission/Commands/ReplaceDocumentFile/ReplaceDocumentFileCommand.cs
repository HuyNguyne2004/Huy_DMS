using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.DocumentSubmission.DTOs;
using MediatR;

namespace CleanArchCqrs.Application.Features.DocumentSubmission.Commands.ReplaceDocumentFile;

/// <summary>
/// Lệnh thay thế tệp mới cho tài liệu (xóa sạch tệp cũ trên S3, bảo toàn 100% metadata).
/// Tuân thủ Clean Architecture: Sử dụng System.IO.Stream tại tầng Application.
/// </summary>
public record ReplaceDocumentFileCommand(
    Guid FileId,
    Stream NewFileStream,
    string NewFileName,
    string NewContentType,
    long NewFileSize
) : IRequest<Result<DocumentFileReplacedDto>>;
