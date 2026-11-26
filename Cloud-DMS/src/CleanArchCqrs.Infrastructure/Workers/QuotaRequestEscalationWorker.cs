using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Quota;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Infrastructure.Workers;

/// <summary>
/// Job định kỳ leo thang <see cref="QuotaRequest"/> còn Pending quá <see cref="QuotaRequestConstants.EscalationDays"/>
/// ngày theo cơ cấu tổ chức: KHÔNG đổi <c>ApproverId</c>, chỉ đặt cờ <c>EscalatedForOverdue</c>, ghi lịch sử
/// và báo cho cấp trên (Employee → TenantAdmin của tổ chức; DepartmentAdmin → SystemAdmin) qua
/// <see cref="IQuotaApproverRouting.GetUpperLevelApproversAsync"/>. Request của TenantAdmin không leo thang.
/// Mỗi request chỉ leo thang một lần (claim bằng ExecuteUpdateAsync).
/// </summary>
public sealed class QuotaRequestEscalationWorker(IServiceScopeFactory scopes, ILogger<QuotaRequestEscalationWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(6));
        do
        {
            try { await ProcessDueEscalationsAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError(ex, "Quota request escalation processing failed."); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>
    /// public để test (integration test cần MySQL thật vì dùng ExecuteUpdateAsync) gọi trực tiếp 1 vòng xử
    /// lý, không cần chờ PeriodicTimer.
    /// </summary>
    public async Task ProcessDueEscalationsAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var migrationLease = await CleanArchCqrs.Infrastructure.StorageMigrations.MigrationOperationGate.WorkerAsync(scope.ServiceProvider, ct);
        if (migrationLease is null) return ;
        ct = CleanArchCqrs.Infrastructure.StorageMigrations.MigrationOperationGate.Cancellation(migrationLease, ct);
        var quotaNotificationService = scope.ServiceProvider.GetRequiredService<IQuotaNotificationService>();
        var routing = scope.ServiceProvider.GetRequiredService<IQuotaApproverRouting>();

        // Lọc đúng điều kiện trong SQL trước Take(100) để request không cần/không thể leo thang không chiếm slot.
        // Request của TenantAdmin (không có cấp trên) bị loại. ProcessOneRequestAsync kiểm lại trong transaction.
        var overdueCutoff = DateTime.UtcNow.AddDays(-QuotaRequestConstants.EscalationDays);
        var requestIds = await db.QuotaRequests.AsNoTracking()
            .Where(r => r.Status == QuotaRequestStatus.Pending
                        && !r.EscalatedForOverdue
                        && r.Requester.IsActive
                        && r.CreatedAt <= overdueCutoff
                        && !r.Requester.UserRoles.Any(ur => ur.Role.Name == QuotaAccountRoles.TenantAdmin))
            .OrderBy(r => r.CreatedAt).ThenBy(r => r.Id)
            .Select(r => r.Id)
            .Take(100)
            .ToArrayAsync(ct);

        foreach (var requestId in requestIds)
        {
            try
            {
                await ProcessOneRequestAsync(db, routing, quotaNotificationService, requestId, ct);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Quota request escalation will be retried for request {RequestId}.", requestId);
            }
        }
    }

    private async Task ProcessOneRequestAsync(
        AppDbContext db,
        IQuotaApproverRouting routing,
        IQuotaNotificationService quotaNotificationService,
        Guid requestId,
        CancellationToken ct)
    {
        var strategy = db.Database.CreateExecutionStrategy();
        var claimedRequestId = await strategy.ExecuteAsync<Guid?>(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);

            var quotaRequest = await db.QuotaRequests.AsNoTracking()
                .SingleOrDefaultAsync(r => r.Id == requestId, ct);

            if (quotaRequest == null
                || quotaRequest.Status != QuotaRequestStatus.Pending
                || quotaRequest.EscalatedForOverdue
                || quotaRequest.CreatedAt > DateTime.UtcNow.AddDays(-QuotaRequestConstants.EscalationDays))
            {
                await transaction.CommitAsync(ct);
                return null;
            }

            // Claim an toàn: chỉ lần chạy claim thành công (affected == 1) mới ghi history/gửi notification.
            // KHÔNG đổi ApproverId.
            var claimed = await db.QuotaRequests
                .Where(r => r.Id == requestId
                            && r.Status == QuotaRequestStatus.Pending
                            && !r.EscalatedForOverdue
                            && r.Requester.IsActive)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.EscalatedForOverdue, true), ct);

            if (claimed != 1)
            {
                await transaction.CommitAsync(ct);
                return null;
            }

            await db.QuotaHistories.AddAsync(new QuotaHistory
            {
                Id = Guid.NewGuid(),
                AccountId = quotaRequest.RequesterId,
                QuotaRequestId = quotaRequest.Id,
                EventType = QuotaHistoryEventType.Escalated,
                OldQuotaBytes = quotaRequest.CurrentQuotaBytes,
                NewQuotaBytes = quotaRequest.CurrentQuotaBytes,
                Note = $"Leo thang do quá hạn xử lý ({QuotaRequestConstants.EscalationDays} ngày).",
                OccurredAt = DateTime.UtcNow
            }, ct);

            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);

            return requestId;
        });

        // Notification gửi SAU commit (ngoài execution strategy) để tránh gửi trùng khi retry.
        if (claimedRequestId == null)
        {
            return;
        }

        var request = await db.QuotaRequests.AsNoTracking().FirstOrDefaultAsync(r => r.Id == requestId, ct);
        if (request == null)
        {
            return;
        }

        var oldApprover = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == request.ApproverId, ct);
        if (oldApprover == null)
        {
            logger.LogWarning(
                "Quota request {RequestId} escalated but approver {ApproverId} no longer exists; notification skipped.",
                requestId, request.ApproverId);
            return;
        }

        var upperLevel = await routing.GetUpperLevelApproversAsync(requestId, ct);
        foreach (var newApprover in upperLevel)
        {
            await quotaNotificationService.NotifyQuotaRequestEscalatedAsync(request, newApprover, oldApprover, ct);
        }
    }
}
