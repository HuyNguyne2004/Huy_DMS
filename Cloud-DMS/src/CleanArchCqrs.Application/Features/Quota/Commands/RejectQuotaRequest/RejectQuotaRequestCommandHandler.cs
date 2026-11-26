using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Quota.DTOs;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Quota.Commands.RejectQuotaRequest;

/// <summary>
/// Từ chối yêu cầu tăng quota (T-21, BR-07). KHÔNG đổi quota nào. Cùng cơ chế optimistic concurrency
/// (RowVersion) với duyệt/huỷ: nếu request bị xử lý đồng thời, chỉ một thao tác thành công.
/// </summary>
public class RejectQuotaRequestCommandHandler : IRequestHandler<RejectQuotaRequestCommand, Result<QuotaRequestDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly IQuotaApproverRouting _approverRouting;
    private readonly IQuotaNotificationService _quotaNotificationService;
    private readonly IQuotaFeatureGate _quotaFeatureGate;

    public RejectQuotaRequestCommandHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        IQuotaApproverRouting approverRouting,
        IQuotaNotificationService quotaNotificationService,
        IQuotaFeatureGate quotaFeatureGate)
    {
        _context = context;
        _currentUserService = currentUserService;
        _approverRouting = approverRouting;
        _quotaNotificationService = quotaNotificationService;
        _quotaFeatureGate = quotaFeatureGate;
    }

    public async Task<Result<QuotaRequestDto>> Handle(
        RejectQuotaRequestCommand request,
        CancellationToken cancellationToken)
    {
        // 0. T-45: feature flag theo tenant.
        if (!await _quotaFeatureGate.IsEnabledForCurrentUserAsync(cancellationToken))
        {
            return Result<QuotaRequestDto>.Failure(QuotaRequestMessages.FeatureDisabled);
        }

        if (!_currentUserService.UserId.HasValue)
        {
            return Result<QuotaRequestDto>.Failure("Không xác định được người dùng.");
        }

        var currentUserId = _currentUserService.UserId.Value;

        // Load CÓ TRACKING để RowVersion dùng được cho optimistic concurrency.
        var quotaRequest = await _context.QuotaRequests
            .FirstOrDefaultAsync(r => r.Id == request.RequestId, cancellationToken);

        if (quotaRequest == null)
        {
            return Result<QuotaRequestDto>.Failure("Yêu cầu tăng quota không tồn tại.");
        }

        // Kiểm tra Pending TRƯỚC quyền: request đã rời Pending cũng làm CanActAsync trả false, cần giữ đúng
        // thông báo AlreadyDecided (cùng thứ tự với luồng duyệt).
        if (quotaRequest.Status != QuotaRequestStatus.Pending)
        {
            return Result<QuotaRequestDto>.Failure(QuotaRequestMessages.AlreadyDecided);
        }

        // Quyền xử lý theo cơ cấu tổ chức (không dùng ApproverId snapshot).
        var scope = await _approverRouting.GetScopeAsync(currentUserId, cancellationToken);
        if (scope == null || !await _approverRouting.CanActAsync(quotaRequest.Id, scope, cancellationToken))
        {
            // CanActAsync đọc lại DB và đòi Pending: request bị người khác xử lý ngay sau bước trên thì báo
            // AlreadyDecided thay vì "không có quyền".
            var stillPending = await _context.QuotaRequests.AsNoTracking()
                .AnyAsync(r => r.Id == quotaRequest.Id && r.Status == QuotaRequestStatus.Pending, cancellationToken);
            return Result<QuotaRequestDto>.Failure(stillPending
                ? "Bạn không có quyền xử lý yêu cầu này."
                : QuotaRequestMessages.AlreadyDecided);
        }

        var now = DateTime.UtcNow;
        quotaRequest.Status = QuotaRequestStatus.Rejected;
        quotaRequest.PendingUniquenessKey = null; // I-2: rời Pending → giải phóng khoá BR-01.
        quotaRequest.RejectionReason = request.RejectionReason.Trim();
        quotaRequest.DecidedAt = now;
        quotaRequest.DecidedByUserId = currentUserId;

        await _context.QuotaHistories.AddAsync(new QuotaHistory
        {
            Id = Guid.NewGuid(),
            AccountId = quotaRequest.RequesterId,
            QuotaRequestId = quotaRequest.Id,
            EventType = QuotaHistoryEventType.Rejected,
            OldQuotaBytes = quotaRequest.CurrentQuotaBytes,
            NewQuotaBytes = quotaRequest.CurrentQuotaBytes,
            Note = "Yêu cầu tăng quota bị từ chối.",
            OccurredAt = now
        }, cancellationToken);

        // Một lần SaveChanges duy nhất (EF tự bọc trong transaction): cập nhật request + ghi history
        // cùng thành công hoặc cùng thất bại. Không có thao tác đọc-sửa-ghi trên bảng khác nên không cần
        // transaction thủ công như luồng duyệt.
        try
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            _context.ChangeTracker.Clear();
            return Result<QuotaRequestDto>.Failure(QuotaRequestMessages.ConcurrencyConflict);
        }

        // T-27: báo cho requester bị từ chối. SaveChanges đã commit thành công, handler này không dùng
        // execution strategy retry nên gọi ngay tại đây không có nguy cơ gửi trùng.
        var requester = await _context.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == quotaRequest.RequesterId, cancellationToken);

        if (requester != null)
        {
            await _quotaNotificationService.NotifyQuotaRequestRejectedAsync(quotaRequest, requester, cancellationToken);
        }

        return Result<QuotaRequestDto>.Success(QuotaRequestDto.FromEntity(quotaRequest));
    }
}
