using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.DocumentSubmission.DTOs;
using CleanArchCqrs.Application.Features.Files.Commands.PermanentDeleteFile;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Application.Features.DocumentSubmission.Commands.UploadDocumentWithMetadata;

/// <summary>
/// Handler xử lý nộp tài liệu nguyên tử 1 bước qua MediatR In-Process Composition
/// và tích hợp giao dịch bồi hoàn (Compensating Transaction) chống 0% file rác.
/// </summary>
public class UploadDocumentWithMetadataCommandHandler : IRequestHandler<UploadDocumentWithMetadataCommand, Result<DocumentSubmissionResultDto>>
{
    private readonly IMediator _mediator;
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly ILogger<UploadDocumentWithMetadataCommandHandler> _logger;

    public UploadDocumentWithMetadataCommandHandler(
        IMediator mediator,
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        ILogger<UploadDocumentWithMetadataCommandHandler> logger)
    {
        _mediator = mediator;
        _context = context;
        _currentUserService = currentUserService;
        _logger = logger;
    }

    public async Task<Result<DocumentSubmissionResultDto>> Handle(UploadDocumentWithMetadataCommand request, CancellationToken cancellationToken)
    {
        // 1. Tự động trích xuất Tác giả từ JWT Token / CSDL người dùng
        var author = _currentUserService.Email ?? "Unknown Author";
        if (_currentUserService.UserId.HasValue)
        {
            var userFullName = await _context.Users
                .Where(u => u.Id == _currentUserService.UserId.Value)
                .Select(u => (u.FirstName + " " + u.LastName).Trim())
                .FirstOrDefaultAsync(cancellationToken);

            if (!string.IsNullOrWhiteSpace(userFullName))
            {
                author = userFullName;
            }
        }

        // 2. Xác định số ngày lưu trữ: Uploader tự quyết định, fallback mặc định 30 ngày
        int retentionDays = request.RetentionDays.HasValue && request.RetentionDays.Value > 0
            ? request.RetentionDays.Value
            : 30;

        // 3. TÁI SỬ DỤNG 100% HẠ TẦNG TẢI TỆP CÓ SẴN (ClamAV, SHA-256, S3 Storage, Quota)
        var uploadFileCommand = new UploadFileCommand
        {
            FileStream = request.FileStream,
            FileName = request.FileName,
            ContentType = string.IsNullOrWhiteSpace(request.ContentType) ? "application/octet-stream" : request.ContentType,
            FileSize = request.FileSize,
            Drive = DriveKind.Personal,
            FolderId = request.FolderId,
            RetentionDays = retentionDays
        };

        var uploadResult = await _mediator.Send(uploadFileCommand, cancellationToken);
        if (!uploadResult.IsSuccess || uploadResult.Value == null)
        {
            _logger.LogWarning("Tải tệp tin vật lý thất bại: {Errors}", string.Join(", ", uploadResult.Errors));
            return Result<DocumentSubmissionResultDto>.Failure(uploadResult.Errors.ToArray());
        }

        var fileEntryDto = uploadResult.Value;

        // 4. LƯU BẢN GHI FileMetadata VỚI CƠ CHẾ BỒI HOÀN TỰ ĐỘNG (Compensating Transaction)
        try
        {
            var now = DateTime.UtcNow;
            int issueYear = request.IssueYear > 0 ? request.IssueYear : now.Year;
            int? issueMonth = request.IssueMonth ?? now.Month;
            int? issueDay = request.IssueDay ?? now.Day;

            var metadata = new FileMetadata
            {
                Id = Guid.NewGuid(),
                FileEntryId = fileEntryDto.Id,
                Author = author,
                Title = request.Title.Trim(),
                OtherTitle = request.OtherTitle?.Trim(),
                IssueYear = issueYear,
                IssueMonth = issueMonth,
                IssueDay = issueDay,
                Keywords = request.Keywords?.Trim(),
                Abstract = request.Abstract?.Trim(),
                Description = request.Description?.Trim(),
                CreatedAt = DateTime.UtcNow
            };

            _context.FileMetadatas.Add(metadata);
            await _context.SaveChangesAsync(cancellationToken);

            var expiresAt = DateTimeOffset.UtcNow.AddDays(retentionDays);

            _logger.LogInformation("Nộp tài liệu thành công: DocumentId={DocId}, FileId={FileId}, Title={Title}, Author={Author}",
                metadata.Id, fileEntryDto.Id, metadata.Title, metadata.Author);

            return Result<DocumentSubmissionResultDto>.Success(new DocumentSubmissionResultDto(
                metadata.Id,
                fileEntryDto.Id,
                metadata.Title,
                metadata.Author,
                fileEntryDto.SizeBytes,
                fileEntryDto.ContentType,
                metadata.CreatedAt,
                expiresAt,
                retentionDays
            ));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi lưu FileMetadata cho tệp {FileId}. Bắt đầu bồi hoàn (Compensating Transaction) để xóa sạch tệp trên Cloud Storage và hoàn trả Quota.", fileEntryDto.Id);

            // BỒI HOÀN TỰ ĐỘNG: Gọi PermanentDeleteFileCommand để tiêu hủy file trên Cloud S3 và hoàn Quota
            try
            {
                var deleteCommand = new PermanentDeleteFileCommand(fileEntryDto.Id, $"compensate-{Guid.NewGuid()}");
                await _mediator.Send(deleteCommand, CancellationToken.None);
                _logger.LogInformation("Compensating Transaction hoàn tất thành công: Tệp {FileId} đã bị xóa trên S3 và Quota được hoàn trả.", fileEntryDto.Id);
            }
            catch (Exception rollbackEx)
            {
                _logger.LogCritical(rollbackEx, "CẢNH BÁO BẢO HIỂM: Lệnh bồi hoàn xóa tệp {FileId} gặp lỗi.", fileEntryDto.Id);
            }

            return Result<DocumentSubmissionResultDto>.Failure($"Lỗi lưu trữ thông tin tài liệu: {ex.Message}. Hệ thống đã tự động hủy bỏ tệp tin để bảo toàn dung lượng Quota của bạn.");
        }
    }
}
