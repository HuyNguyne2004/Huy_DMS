using System.Text.Json;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.DocumentSubmission.DTOs;
using CleanArchCqrs.Application.Features.Files.Commands.BeginMultipartUpload;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Application.Features.DocumentSubmission.Commands.InitDocumentSubmission;

/// <summary>
/// Handler xử lý khởi tạo phiên nộp tài liệu dung lượng lớn theo Session-First Architecture.
/// Lưu trữ tạm thời siêu dữ liệu (PendingMetadataJson) trong FileUploadSession để kích hoạt khi hoàn tất.
/// </summary>
public class InitDocumentSubmissionCommandHandler : IRequestHandler<InitDocumentSubmissionCommand, Result<InitDocumentSubmissionResultDto>>
{
    private readonly IMediator _mediator;
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly ILogger<InitDocumentSubmissionCommandHandler> _logger;

    public InitDocumentSubmissionCommandHandler(
        IMediator mediator,
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        ILogger<InitDocumentSubmissionCommandHandler> logger)
    {
        _mediator = mediator;
        _context = context;
        _currentUserService = currentUserService;
        _logger = logger;
    }

    public async Task<Result<InitDocumentSubmissionResultDto>> Handle(InitDocumentSubmissionCommand request, CancellationToken cancellationToken)
    {
        // 1. Tự động xác định Tác giả từ JWT Token / CSDL người dùng nếu chưa được chỉ định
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

        var effectiveAuthor = string.IsNullOrWhiteSpace(request.Metadata.Author) ? author : request.Metadata.Author.Trim();
        var metadataToStore = request.Metadata with { Author = effectiveAuthor };

        // 2. Khởi tạo phiên Upload qua MultipartUploadService
        try
        {
            var beginCmd = new BeginMultipartUploadCommand(
                FileName: request.FileName,
                SizeBytes: request.FileSize,
                FolderId: request.Metadata.FolderId,
                ReplaceFileId: null,
                IdempotencyKey: $"doc-sub-{Guid.NewGuid():N}",
                Drive: DriveKind.Personal,
                DepartmentId: null,
                ArchiveKind: null
            );

            var sessionDto = await _mediator.Send(beginCmd, cancellationToken);
            if (sessionDto == null)
            {
                return Result<InitDocumentSubmissionResultDto>.Failure("Không thể khởi tạo phiên tải lên tệp.");
            }

            // 3. Gắn siêu dữ liệu tạm thời vào FileUploadSession (PendingMetadataJson)
            var session = await _context.FileUploadSessions
                .FirstOrDefaultAsync(s => s.Id == sessionDto.SessionId, cancellationToken);

            if (session != null)
            {
                session.PendingMetadataJson = JsonSerializer.Serialize(metadataToStore);
                await _context.SaveChangesAsync(cancellationToken);
            }
            else
            {
                _logger.LogWarning("Không tìm thấy FileUploadSession {SessionId} để lưu PendingMetadataJson.", sessionDto.SessionId);
            }

            var partSize = sessionDto.PartSizeBytes > 0 ? sessionDto.PartSizeBytes : sessionDto.RecommendedChunkSizeBytes;
            var totalParts = sessionDto.TotalParts ?? (int)Math.Ceiling((double)request.FileSize / (partSize > 0 ? partSize : 16 * 1024 * 1024));

            _logger.LogInformation("Khởi tạo phiên nộp tài liệu thành công: SessionId={SessionId}, File={FileName}, Title={Title}",
                sessionDto.SessionId, request.FileName, metadataToStore.Title);

            return Result<InitDocumentSubmissionResultDto>.Success(new InitDocumentSubmissionResultDto(
                SessionId: sessionDto.SessionId,
                FileId: sessionDto.FileId,
                FileName: request.FileName,
                FileSizeBytes: request.FileSize,
                PartSizeBytes: partSize,
                TotalParts: totalParts,
                Protocol: sessionDto.Protocol,
                DirectUploadUrl: sessionDto.DirectUploadUrl,
                ExpiresAt: sessionDto.ExpiresAt
            ));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi khởi tạo phiên nộp tài liệu cho tệp {FileName}", request.FileName);
            return Result<InitDocumentSubmissionResultDto>.Failure($"Lỗi khởi tạo phiên nộp tài liệu: {ex.Message}");
        }
    }
}
