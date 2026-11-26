using System.Security.Cryptography;
using System.Text;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Application.Features.DocumentSubmission.Commands.UpdateDocumentMetadata;

/// <summary>
/// Handler cập nhật thông tin mô tả siêu dữ liệu tài liệu.
/// Tuyệt đối không can thiệp tệp vật lý trên Cloud Storage và không thay đổi Quota.
/// </summary>
public class UpdateDocumentMetadataCommandHandler : IRequestHandler<UpdateDocumentMetadataCommand, Result<Unit>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly ILogger<UpdateDocumentMetadataCommandHandler> _logger;

    public UpdateDocumentMetadataCommandHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        ILogger<UpdateDocumentMetadataCommandHandler> logger)
    {
        _context = context;
        _currentUserService = currentUserService;
        _logger = logger;
    }

    public async Task<Result<Unit>> Handle(UpdateDocumentMetadataCommand request, CancellationToken cancellationToken)
    {
        var currentUserId = _currentUserService.UserId;
        if (!currentUserId.HasValue)
        {
            return Result<Unit>.Failure("Yêu cầu không hợp lệ: Chưa xác thực danh tính người dùng.");
        }

        var fileEntry = await _context.FileEntries
            .Include(f => f.Metadata)
            .FirstOrDefaultAsync(f => f.Id == request.FileId && !f.IsDeleted, cancellationToken);

        if (fileEntry == null)
        {
            return Result<Unit>.Failure("Tài liệu không tồn tại hoặc đã bị xóa.");
        }

        // Kiểm tra quyền sở hữu (Anti-IDOR)
        if (fileEntry.OwnerId != currentUserId.Value && _currentUserService.Role != "TenantAdmin")
        {
            return Result<Unit>.Failure("Bạn không có quyền chỉnh sửa thông tin của tài liệu này.");
        }

        if (fileEntry.Metadata == null)
        {
            // Nếu tệp chưa có metadata, tạo mới
            var author = _currentUserService.Email ?? "Unknown Author";
            var userFullName = await _context.Users
                .Where(u => u.Id == currentUserId.Value)
                .Select(u => (u.FirstName + " " + u.LastName).Trim())
                .FirstOrDefaultAsync(cancellationToken);

            if (!string.IsNullOrWhiteSpace(userFullName))
            {
                author = userFullName;
            }

            fileEntry.Metadata = new FileMetadata
            {
                Id = Guid.NewGuid(),
                FileEntryId = fileEntry.Id,
                Author = author,
                Title = request.Title.Trim(),
                OtherTitle = request.OtherTitle?.Trim(),
                IssueYear = request.IssueYear,
                IssueMonth = request.IssueMonth,
                IssueDay = request.IssueDay,
                Keywords = request.Keywords?.Trim(),
                Abstract = request.Abstract?.Trim(),
                Description = request.Description?.Trim(),
                CreatedAt = DateTime.UtcNow
            };
            _context.FileMetadatas.Add(fileEntry.Metadata);
        }
        else
        {
            // Cập nhật thông tin trên bản ghi hiện có
            fileEntry.Metadata.Title = request.Title.Trim();
            fileEntry.Metadata.OtherTitle = request.OtherTitle?.Trim();
            fileEntry.Metadata.IssueYear = request.IssueYear;
            fileEntry.Metadata.IssueMonth = request.IssueMonth;
            fileEntry.Metadata.IssueDay = request.IssueDay;
            fileEntry.Metadata.Keywords = request.Keywords?.Trim();
            fileEntry.Metadata.Abstract = request.Abstract?.Trim();
            fileEntry.Metadata.Description = request.Description?.Trim();
            fileEntry.Metadata.SetUpdatedAt();
        }

        fileEntry.SetUpdatedAt();

        var operationKey = Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes($"update-metadata:{fileEntry.Id:N}:{DateTime.UtcNow.Ticks}"))).ToLowerInvariant();

        _context.DocumentOutboxMessages.Add(new DocumentOutboxMessage
        {
            TenantId = fileEntry.TenantId,
            FileId = fileEntry.Id,
            DocumentVersion = fileEntry.DocumentVersion,
            EventType = "DocumentCreated",
            IdempotencyKey = operationKey,
            Payload = "{}"
        });

        await _context.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Cập nhật siêu dữ liệu thành công cho tài liệu {FileId}.", fileEntry.Id);
        return Result<Unit>.Success(Unit.Value);
    }
}
