using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Quota.Commands.CancelQuotaRequest;

/// <summary>
/// Xử lý huỷ yêu cầu tăng quota (BR-06, E-01). Dùng optimistic concurrency qua RowVersion của
/// QuotaRequest để chống race condition với luồng duyệt/từ chối (T-19, xử lý ở task sau).
/// </summary>
public class CancelQuotaRequestCommandHandler : IRequestHandler<CancelQuotaRequestCommand, Result>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly IQuotaFeatureGate _quotaFeatureGate;

    public CancelQuotaRequestCommandHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        IQuotaFeatureGate quotaFeatureGate)
    {
        _context = context;
        _currentUserService = currentUserService;
        _quotaFeatureGate = quotaFeatureGate;
    }

    public async Task<Result> Handle(CancelQuotaRequestCommand request, CancellationToken cancellationToken)
    {
        // 0. T-45: feature flag theo tenant.
        if (!await _quotaFeatureGate.IsEnabledForCurrentUserAsync(cancellationToken))
        {
            return Result.Failure(QuotaRequestMessages.FeatureDisabled);
        }

        if (!_currentUserService.UserId.HasValue)
        {
            return Result.Failure("Không xác định được người dùng.");
        }

        var currentUserId = _currentUserService.UserId.Value;

        // 1. Load KHÔNG AsNoTracking để RowVersion dùng được cho optimistic concurrency.
        var quotaRequest = await _context.QuotaRequests
            .FirstOrDefaultAsync(r => r.Id == request.RequestId, cancellationToken);

        if (quotaRequest == null)
        {
            return Result.Failure("Yêu cầu tăng quota không tồn tại.");
        }

        // 2. Chỉ người tạo mới huỷ được request của mình.
        if (quotaRequest.RequesterId != currentUserId)
        {
            return Result.Failure("Bạn không có quyền huỷ yêu cầu này.");
        }

        // 3. BR-06: chỉ huỷ được khi đang ở trạng thái Pending.
        if (quotaRequest.Status != QuotaRequestStatus.Pending)
        {
            return Result.Failure("Chỉ có thể huỷ yêu cầu đang ở trạng thái Chờ duyệt.");
        }

        quotaRequest.Status = QuotaRequestStatus.Cancelled;
        quotaRequest.PendingUniquenessKey = null; // I-2: rời Pending → giải phóng khoá BR-01.
        quotaRequest.DecidedAt = DateTime.UtcNow;
        quotaRequest.DecidedByUserId = currentUserId;

        var history = new QuotaHistory
        {
            Id = Guid.NewGuid(),
            AccountId = quotaRequest.RequesterId,
            QuotaRequestId = quotaRequest.Id,
            EventType = QuotaHistoryEventType.Cancelled,
            OldQuotaBytes = quotaRequest.CurrentQuotaBytes,
            NewQuotaBytes = quotaRequest.CurrentQuotaBytes,
            Note = "Người tạo tự huỷ yêu cầu tăng quota.",
            OccurredAt = DateTime.UtcNow
        };

        await _context.QuotaHistories.AddAsync(history, cancellationToken);

        // 4. Optimistic concurrency: nếu người duyệt đã xử lý request đồng thời (RowVersion đã đổi),
        // SaveChangesAsync sẽ ném DbUpdateConcurrencyException — chỉ một trong hai thao tác thành công.
        try
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result.Failure("Yêu cầu đã được xử lý trước khi bạn huỷ, không thể huỷ nữa.");
        }

        return Result.Success();
    }
}
