using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Application.Features.DocumentSubmission.Commands.ExtendDocumentRetention;

/// <summary>
/// Handler gia hạn thời hạn lưu trữ tệp tin: Cập nhật ExpiresAt và reset ExpiryWarningSentAt.
/// </summary>
public class ExtendDocumentRetentionCommandHandler : IRequestHandler<ExtendDocumentRetentionCommand, Result<DateTimeOffset>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly ILogger<ExtendDocumentRetentionCommandHandler> _logger;

    public ExtendDocumentRetentionCommandHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        ILogger<ExtendDocumentRetentionCommandHandler> logger)
    {
        _context = context;
        _currentUserService = currentUserService;
        _logger = logger;
    }

    public async Task<Result<DateTimeOffset>> Handle(ExtendDocumentRetentionCommand request, CancellationToken cancellationToken)
    {
        var currentUserId = _currentUserService.UserId;
        if (!currentUserId.HasValue)
        {
            return Result<DateTimeOffset>.Failure("Yêu cầu không hợp lệ: Chưa xác thực danh tính người dùng.");
        }

        var fileEntry = await _context.FileEntries
            .FirstOrDefaultAsync(f => f.Id == request.FileId && !f.IsDeleted, cancellationToken);

        if (fileEntry == null)
        {
            return Result<DateTimeOffset>.Failure("Tệp tin không tồn tại hoặc đã bị xóa.");
        }

        // Kiểm tra quyền sở hữu (Anti-IDOR)
        if (fileEntry.OwnerId != currentUserId.Value && _currentUserService.Role != "TenantAdmin")
        {
            return Result<DateTimeOffset>.Failure("Bạn không có quyền gia hạn thời gian lưu trữ của tệp tin này.");
        }

        // Tính toán mốc thời gian hết hạn mới
        var baseDate = fileEntry.ExpiresAt.HasValue && fileEntry.ExpiresAt.Value > DateTimeOffset.UtcNow
            ? fileEntry.ExpiresAt.Value
            : DateTimeOffset.UtcNow;

        fileEntry.ExpiresAt = baseDate.AddDays(request.AdditionalDays);
        fileEntry.ExpiryWarningSentAt = null; // Reset để gửi lại cảnh báo trước 7 ngày ở chu kỳ mới
        fileEntry.SetUpdatedAt();

        // Ghi AuditLog
        _context.AuditLogs.Add(new AuditLog
        {
            Id = Guid.NewGuid(),
            TenantId = fileEntry.TenantId,
            UserId = currentUserId.Value,
            Action = "ExtendFileRetention",
            EntityName = "FileEntry",
            Details = $"Gia hạn lưu trữ thêm {request.AdditionalDays} ngày cho tệp '{fileEntry.Name}'. Mốc hết hạn mới: {fileEntry.ExpiresAt:dd/MM/yyyy HH:mm:ss} UTC.",
            CreatedAt = DateTime.UtcNow
        });

        await _context.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Gia hạn tệp {FileId} thành công thêm {Days} ngày. ExpiresAt mới: {ExpiresAt}",
            fileEntry.Id, request.AdditionalDays, fileEntry.ExpiresAt);

        return Result<DateTimeOffset>.Success(fileEntry.ExpiresAt.Value);
    }
}
