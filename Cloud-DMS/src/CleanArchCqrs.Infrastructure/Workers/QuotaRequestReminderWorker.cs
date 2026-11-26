using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Quota;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Infrastructure.Workers;

/// <summary>
/// Job định kỳ nhắc về <see cref="CleanArchCqrs.Domain.Entities.QuotaRequest"/> còn Pending quá 3 ngày.
/// Người nhận là mọi người duyệt hiện đủ quyền theo cơ cấu tổ chức
/// (<see cref="IQuotaApproverRouting.GetEligibleApproversAsync"/>; sau leo thang gồm cả hai cấp).
/// <list type="bullet">
/// <item>
/// Chặn nhắc lặp quá tần suất: chỉ nhắc nếu <c>LastReminderSentAt == null</c> hoặc đã quá
/// <see cref="QuotaRequestConstants.ReminderIntervalHours"/> giờ kể từ lần nhắc trước.
/// </item>
/// <item>
/// Claim an toàn bằng <c>ExecuteUpdateAsync</c> với WHERE giống điều kiện chọn ở trên (Status Pending, quá
/// 3 ngày, và chưa nhắc/đã quá 24h) — cùng convention với <see cref="QuotaGrantExpiryWorker"/>: chỉ lần
/// chạy claim thành công (affected == 1) mới được gửi notification/email, tránh 2 lần chạy worker song song
/// nhắc trùng trên cùng request.
/// </item>
/// </list>
/// </summary>
public sealed class QuotaRequestReminderWorker(IServiceScopeFactory scopes, ILogger<QuotaRequestReminderWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(6));
        do
        {
            try { await ProcessDueRemindersAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError(ex, "Quota request reminder processing failed."); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>
    /// public để test (integration test cần MySQL thật vì dùng ExecuteUpdateAsync) gọi trực tiếp 1 vòng xử
    /// lý, không cần chờ PeriodicTimer.
    /// </summary>
    public async Task ProcessDueRemindersAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var migrationLease = await CleanArchCqrs.Infrastructure.StorageMigrations.MigrationOperationGate.WorkerAsync(scope.ServiceProvider, ct);
        if (migrationLease is null) return ;
        ct = CleanArchCqrs.Infrastructure.StorageMigrations.MigrationOperationGate.Cancellation(migrationLease, ct);
        var quotaNotificationService = scope.ServiceProvider.GetRequiredService<IQuotaNotificationService>();
        var routing = scope.ServiceProvider.GetRequiredService<IQuotaApproverRouting>();
        var now = DateTime.UtcNow;
        var createdBefore = now.AddDays(-3);
        var reminderCooldown = now.AddHours(-QuotaRequestConstants.ReminderIntervalHours);

        var requestIds = await db.QuotaRequests.AsNoTracking()
            .Where(r => r.Status == QuotaRequestStatus.Pending
                        && r.CreatedAt <= createdBefore
                        && r.Requester.IsActive
                        && (r.LastReminderSentAt == null || r.LastReminderSentAt <= reminderCooldown))
            .OrderBy(r => r.CreatedAt).ThenBy(r => r.Id)
            .Select(r => r.Id)
            .Take(50)
            .ToArrayAsync(ct);

        foreach (var requestId in requestIds)
        {
            try
            {
                await ProcessOneRequestAsync(db, routing, quotaNotificationService, requestId, ct);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Quota request reminder will be retried for request {RequestId}.", requestId);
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
        var now = DateTime.UtcNow;
        var createdBefore = now.AddDays(-3);
        var reminderCooldown = now.AddHours(-QuotaRequestConstants.ReminderIntervalHours);

        // Claim an toàn: WHERE giống điều kiện chọn phía trên — chỉ claim thành công (affected == 1) mới
        // được gửi nhắc, tránh nhắc trùng khi worker chạy lại/nhiều instance chạy đồng thời trên cùng request.
        var claimed = await db.QuotaRequests
            .Where(r => r.Id == requestId
                        && r.Status == QuotaRequestStatus.Pending
                        && r.CreatedAt <= createdBefore
                        && r.Requester.IsActive
                        && (r.LastReminderSentAt == null || r.LastReminderSentAt <= reminderCooldown))
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.LastReminderSentAt, now), ct);

        if (claimed != 1)
        {
            return;
        }

        var quotaRequest = await db.QuotaRequests.AsNoTracking().SingleAsync(r => r.Id == requestId, ct);
        var approvers = await routing.GetEligibleApproversAsync(requestId, ct);

        if (approvers.Count == 0)
        {
            logger.LogWarning(
                "Quota request {RequestId} is due for reminder but has no eligible approver; skipped.", requestId);
            return;
        }

        foreach (var approver in approvers)
        {
            await quotaNotificationService.NotifyQuotaRequestReminderAsync(quotaRequest, approver, ct);
        }
    }
}
