using System.Text.Json;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.DocumentSubmission.DTOs;
using CleanArchCqrs.Application.Features.Files.Commands.BeginMultipartUpload;
using CleanArchCqrs.Application.Features.Files.Commands.PermanentDeleteFile;
using CleanArchCqrs.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Application.Features.DocumentSubmission.Commands.CompleteDocumentSubmission;

/// <summary>
/// Handler xử lý hoàn tất nộp tài liệu dung lượng lớn theo Session-First Architecture.
/// Ghép tệp tin trên Cloud Storage, tạo FileMetadata chính thức và dọn dẹp dữ liệu phiên tạm.
/// </summary>
public class CompleteDocumentSubmissionCommandHandler : IRequestHandler<CompleteDocumentSubmissionCommand, Result<DocumentSubmissionResultDto>>
{
    private readonly IMediator _mediator;
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly ILogger<CompleteDocumentSubmissionCommandHandler> _logger;

    public CompleteDocumentSubmissionCommandHandler(
        IMediator mediator,
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        ILogger<CompleteDocumentSubmissionCommandHandler> logger)
    {
        _mediator = mediator;
        _context = context;
        _currentUserService = currentUserService;
        _logger = logger;
    }

    public async Task<Result<DocumentSubmissionResultDto>> Handle(CompleteDocumentSubmissionCommand request, CancellationToken cancellationToken)
    {
        // 1. Kiểm tra sự tồn tại của phiên tải lên
        var session = await _context.FileUploadSessions
            .FirstOrDefaultAsync(s => s.Id == request.SessionId, cancellationToken);

        if (session == null)
        {
            return Result<DocumentSubmissionResultDto>.Failure("Phiên tải lên không tồn tại.");
        }

        // 2. Chống IDOR: Chỉ người khởi tạo phiên mới có quyền hoàn tất
        if (_currentUserService.UserId.HasValue && session.UserId != _currentUserService.UserId.Value)
        {
            return Result<DocumentSubmissionResultDto>.Failure("Bạn không có quyền hoàn tất phiên nộp tài liệu này.");
        }

        // 3. Đọc và xác thực siêu dữ liệu tạm thời đã lưu từ bước Init
        if (string.IsNullOrWhiteSpace(session.PendingMetadataJson))
        {
            return Result<DocumentSubmissionResultDto>.Failure("Không tìm thấy siêu dữ liệu tài liệu hợp lệ trong phiên nộp này.");
        }

        DocumentMetadataDto? metadataDto;
        try
        {
            metadataDto = JsonSerializer.Deserialize<DocumentMetadataDto>(session.PendingMetadataJson);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi giải mã PendingMetadataJson cho phiên {SessionId}", request.SessionId);
            return Result<DocumentSubmissionResultDto>.Failure("Dữ liệu siêu dữ liệu tài liệu bị lỗi hoặc không đúng định dạng.");
        }

        if (metadataDto == null)
        {
            return Result<DocumentSubmissionResultDto>.Failure("Siêu dữ liệu tài liệu bị trống.");
        }

        // 4. Ghép các phần tải lên và tạo tệp tin vật lý qua CompleteMultipartUploadCommand
        MultipartCompletionDto completionResult;
        try
        {
            var completeMultipartCmd = new CompleteMultipartUploadCommand(
                SessionId: request.SessionId,
                Parts: request.Parts,
                ExternalCloudFileId: request.ExternalCloudFileId
            );

            completionResult = await _mediator.Send(completeMultipartCmd, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Ghép tệp tin cho phiên {SessionId} thất bại.", request.SessionId);
            return Result<DocumentSubmissionResultDto>.Failure($"Lỗi khi hoàn tất tải tệp lên Cloud: {ex.Message}");
        }

        // 5. Lấy FileEntry vừa tạo để gắn siêu dữ liệu
        var fileEntry = await _context.FileEntries
            .FirstOrDefaultAsync(f => f.Id == completionResult.FileId, cancellationToken);

        if (fileEntry == null)
        {
            return Result<DocumentSubmissionResultDto>.Failure("Không tìm thấy thông tin tệp tin sau khi hoàn tất tải lên.");
        }

        // 6. Gắn FileMetadata chính thức với cơ chế bồi hoàn tự động
        try
        {
            var now = DateTime.UtcNow;
            int issueYear = metadataDto.IssueYear > 0 ? metadataDto.IssueYear : now.Year;
            int? issueMonth = metadataDto.IssueMonth ?? now.Month;
            int? issueDay = metadataDto.IssueDay ?? now.Day;
            int retentionDays = metadataDto.RetentionDays > 0 ? metadataDto.RetentionDays : 30;
            var expiresAt = DateTimeOffset.UtcNow.AddDays(retentionDays);

            fileEntry.ExpiresAt = expiresAt;

            var metadata = new FileMetadata
            {
                Id = Guid.NewGuid(),
                FileEntryId = fileEntry.Id,
                Author = metadataDto.Author ?? "Unknown Author",
                Title = metadataDto.Title.Trim(),
                OtherTitle = metadataDto.OtherTitle?.Trim(),
                IssueYear = issueYear,
                IssueMonth = issueMonth,
                IssueDay = issueDay,
                Keywords = metadataDto.Keywords?.Trim(),
                Abstract = metadataDto.Abstract?.Trim(),
                Description = metadataDto.Description?.Trim(),
                CreatedAt = DateTime.UtcNow
            };

            _context.FileMetadatas.Add(metadata);

            // Xóa PendingMetadataJson để giải phóng dữ liệu phiên
            session.PendingMetadataJson = null;

            await _context.SaveChangesAsync(cancellationToken);

            _logger.LogInformation("Nộp tài liệu Session-First thành công: DocumentId={DocId}, FileId={FileId}, Title={Title}, Author={Author}",
                metadata.Id, fileEntry.Id, metadata.Title, metadata.Author);

            return Result<DocumentSubmissionResultDto>.Success(new DocumentSubmissionResultDto(
                metadata.Id,
                fileEntry.Id,
                metadata.Title,
                metadata.Author,
                fileEntry.SizeBytes,
                fileEntry.ContentType,
                metadata.CreatedAt,
                expiresAt,
                retentionDays
            ));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi lưu FileMetadata cho tệp {FileId}. Bồi hoàn xóa tệp.", fileEntry.Id);

            // Bồi hoàn tự động: Xóa tệp và hoàn Quota
            try
            {
                var deleteCommand = new PermanentDeleteFileCommand(fileEntry.Id, $"compensate-{Guid.NewGuid():N}");
                await _mediator.Send(deleteCommand, CancellationToken.None);
                _logger.LogInformation("Compensating Transaction hoàn tất thành công: Tệp {FileId} đã được dọn sạch.", fileEntry.Id);
            }
            catch (Exception rollbackEx)
            {
                _logger.LogCritical(rollbackEx, "LỖI BỒI HOÀN: Không thể xóa tệp {FileId}", fileEntry.Id);
            }

            return Result<DocumentSubmissionResultDto>.Failure($"Lỗi lưu siêu dữ liệu tài liệu: {ex.Message}. Hệ thống đã tự động hủy bỏ tệp tin.");
        }
    }
}
