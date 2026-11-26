using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Quota.Services;

public class PendingQuotaRequestCanceller : IPendingQuotaRequestCanceller
{
    private readonly IApplicationDbContext _context;

    public PendingQuotaRequestCanceller(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<IReadOnlyList<QuotaRequest>> CancelPendingForRequesterAsync(
        Guid requesterId, string reason, Guid? actorUserId, CancellationToken ct)
    {
        var pending = await _context.QuotaRequests
            .Where(r => r.RequesterId == requesterId && r.Status == QuotaRequestStatus.Pending)
            .ToListAsync(ct);

        var now = DateTime.UtcNow;
        foreach (var request in pending)
        {
            request.Status = QuotaRequestStatus.Cancelled;
            request.PendingUniquenessKey = null;
            request.DecidedAt = now;
            request.DecidedByUserId = actorUserId;

            await _context.QuotaHistories.AddAsync(new QuotaHistory
            {
                Id = Guid.NewGuid(),
                AccountId = request.RequesterId,
                QuotaRequestId = request.Id,
                EventType = QuotaHistoryEventType.Cancelled,
                OldQuotaBytes = request.CurrentQuotaBytes,
                NewQuotaBytes = request.CurrentQuotaBytes,
                Note = $"Tự động huỷ: {reason}",
                OccurredAt = now
            }, ct);
        }

        return pending;
    }
}
