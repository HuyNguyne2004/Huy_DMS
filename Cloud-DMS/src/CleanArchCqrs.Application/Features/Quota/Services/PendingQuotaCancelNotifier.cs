using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Quota.Services;

/// <summary>
/// Gửi thông báo "tự huỷ" sau khi handler đã commit. Không bao giờ ném lỗi ra ngoài.
/// </summary>
public static class PendingQuotaCancelNotifier
{
    public static async Task NotifyAsync(
        IApplicationDbContext context,
        IQuotaNotificationService notifier,
        IReadOnlyCollection<QuotaRequest> cancelled,
        string reason,
        CancellationToken ct)
    {
        if (cancelled.Count == 0) return;

        try
        {
            var requesterId = cancelled.First().RequesterId;
            var requester = await context.Users.AsNoTracking()
                .FirstOrDefaultAsync(u => u.Id == requesterId, ct);
            if (requester == null) return;

            foreach (var request in cancelled)
            {
                await notifier.NotifyQuotaRequestAutoCancelledAsync(request, requester, reason, ct);
            }
        }
        catch
        {
            // Best-effort: giao dịch chính đã commit, lỗi thông báo không được làm hỏng kết quả.
        }
    }
}
