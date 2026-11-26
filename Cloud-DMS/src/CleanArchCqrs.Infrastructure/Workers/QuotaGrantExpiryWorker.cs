using System.Data;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.Quota.Locking;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Infrastructure.Workers;

/// <summary>
/// T-24 (Phase 5, US-06, E-05, BR-10, Q-7): job định kỳ thu hồi <see cref="QuotaGrant"/> (quota tạm thời)
/// đã hết hạn.
/// <list type="bullet">
/// <item>
/// Claim an toàn bằng <c>ExecuteUpdateAsync</c> (WHERE Id + Status == Active) TRƯỚC khi trừ quota — nếu số
/// dòng ảnh hưởng != 1, grant đã được một lần chạy khác (worker khác, hoặc lần chạy trước) xử lý rồi, bỏ
/// qua ngay. Nhờ vậy chạy lại worker nhiều lần trên cùng dữ liệu KHÔNG trừ quota 2 lần (idempotent).
/// </item>
/// <item>
/// Field quota bị TRỪ lấy từ <c>QuotaGrant.TargetKind/TargetEntityId</c> đã lưu lúc duyệt (User →
/// <c>UserStorageQuota.QuotaBytes</c>; Department → <c>Department.QuotaBytes</c>; Tenant →
/// <c>Tenant.StorageQuotaBytes</c>) — không resolve lại theo role hiện tại (final review I-1); dùng đọc-sửa-ghi trong
/// transaction — NHẤT QUÁN với cách <c>DecideQuotaRequestCommandHandler</c> đã TĂNG (handler đó cũng
/// đọc-sửa-ghi field quota, không dùng <c>ExecuteUpdateAsync</c> atomic increment cho field quota; chỉ
/// <c>QuotaRequest.RowVersion</c> mới có optimistic concurrency ở đó). Worker này không cần RowVersion
/// trên field quota vì đã loại trừ race "xử lý trùng 1 grant" ngay ở bước claim phía trên — Decide/Cancel
/// không bao giờ sửa field quota của requester dựa trên GrantedBytes, nên không có xung đột ghi đồng thời
/// cùng field theo cùng kiểu cần optimistic concurrency ở đây.
/// </item>
/// <item>
/// Không cho field quota xuống âm (<c>Math.Max(0, ...)</c>) — phòng trường hợp admin đã chỉnh tay quota
/// xuống thấp hơn qua Allocate* trong lúc grant còn hiệu lực.
/// </item>
/// <item>
/// <c>ExpiresAt</c> lưu UTC tuyệt đối (thống nhất từ T-13) — so sánh trực tiếp với
/// <see cref="DateTime.UtcNow"/>, không cần quy đổi múi giờ Asia/Saigon ở bước này (việc tính theo ngày
/// lịch Saigon chỉ áp dụng lúc TẠO request — T-13, đã xong).
/// </item>
/// <item>CHƯA gửi notification/email ở đây — thuộc T-27 (Phase 6, task sau).</item>
/// </list>
/// </summary>
public sealed class QuotaGrantExpiryWorker(IServiceScopeFactory scopes, ILogger<QuotaGrantExpiryWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        do
        {
            try { await ProcessExpiredGrantsAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError(ex, "Quota grant expiry processing failed."); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>
    /// public để test (integration test cần MySQL thật vì dùng ExecuteUpdateAsync) gọi trực tiếp 1 vòng xử
    /// lý, không cần chờ PeriodicTimer.
    /// </summary>
    public async Task ProcessExpiredGrantsAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var migrationLease = await CleanArchCqrs.Infrastructure.StorageMigrations.MigrationOperationGate.WorkerAsync(scope.ServiceProvider, ct);
        if (migrationLease is null) return ;
        ct = CleanArchCqrs.Infrastructure.StorageMigrations.MigrationOperationGate.Cancellation(migrationLease, ct);
        var quotaAllocationService = scope.ServiceProvider.GetRequiredService<IQuotaAllocationService>();
        var quotaNotificationService = scope.ServiceProvider.GetRequiredService<IQuotaNotificationService>();
        var lockMonitor = scope.ServiceProvider.GetRequiredService<IQuotaLockMonitor>();
        var now = DateTime.UtcNow;

        var grantIds = await db.QuotaGrants.AsNoTracking()
            .Where(g => g.Status == QuotaGrantStatus.Active && g.ExpiresAt <= now)
            .OrderBy(g => g.ExpiresAt).ThenBy(g => g.Id)
            .Select(g => g.Id)
            .Take(50)
            .ToArrayAsync(ct);

        foreach (var grantId in grantIds)
        {
            try
            {
                await ProcessOneGrantAsync(db, quotaAllocationService, quotaNotificationService, lockMonitor, grantId, ct);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Quota grant expiry will be retried for grant {GrantId}.", grantId);
            }
        }
    }

    private sealed record ExpiredGrantInfo(
        Guid AccountId, long GrantedBytes, Guid QuotaRequestId,
        QuotaOwnerKind OwnerKind, Guid TargetEntityId);

    private async Task ProcessOneGrantAsync(
        AppDbContext db,
        IQuotaAllocationService quotaAllocationService,
        IQuotaNotificationService quotaNotificationService,
        IQuotaLockMonitor lockMonitor,
        Guid grantId,
        CancellationToken ct)
    {
        var strategy = db.Database.CreateExecutionStrategy();
        var expiredInfo = await strategy.ExecuteAsync<ExpiredGrantInfo?>(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);

            // 1. Claim an toàn: chỉ lần chạy claim thành công (affected == 1) mới được trừ quota — tránh
            // trừ trùng khi worker chạy lại hoặc nhiều instance chạy đồng thời trên cùng 1 grant.
            var claimed = await db.QuotaGrants
                .Where(g => g.Id == grantId && g.Status == QuotaGrantStatus.Active)
                .ExecuteUpdateAsync(s => s.SetProperty(g => g.Status, QuotaGrantStatus.Expired), ct);

            if (claimed != 1)
            {
                await transaction.CommitAsync(ct);
                return null;
            }

            var grant = await db.QuotaGrants.AsNoTracking().SingleAsync(g => g.Id == grantId, ct);

            // I-1: field cần trừ lấy từ TargetKind/TargetEntityId đã lưu lúc duyệt, không suy theo role
            // hiện tại của Account (role/phòng ban có thể đã đổi giữa lúc duyệt và lúc hết hạn).
            // Map QuotaGrantTargetKind string → QuotaOwnerKind enum.
            var ownerKind = grant.TargetKind switch
            {
                QuotaGrantTargetKind.Tenant     => (QuotaOwnerKind?)QuotaOwnerKind.Tenant,
                QuotaGrantTargetKind.Department => QuotaOwnerKind.Department,
                QuotaGrantTargetKind.User       => QuotaOwnerKind.User,
                _                               => (QuotaOwnerKind?)null
            };

            if (ownerKind is null)
            {
                logger.LogWarning(
                    "Quota grant {GrantId} expired but TargetKind '{TargetKind}' is unknown; marked Expired without decrement.",
                    grantId, grant.TargetKind);
                await transaction.CommitAsync(ct);
                return null;
            }

            // Kiểm tra entity tồn tại trước khi trừ.
            var entityExists = await EntityExistsAsync(db, ownerKind.Value, grant.TargetEntityId, ct);
            if (!entityExists)
            {
                logger.LogWarning(
                    "Quota grant {GrantId} expired but target entity {TargetKind}/{TargetEntityId} no longer exists; marked Expired without decrement.",
                    grantId, grant.TargetKind, grant.TargetEntityId);
                await transaction.CommitAsync(ct);
                return null;
            }

            // 2. Kẹp lượng bớt: min(GrantedBytes, tổng hiện tại của chủ) — tránh lỗi nếu admin đã
            // giảm quota tay xuống dưới GrantedBytes trong khi grant còn hiệu lực.
            var currentAllocations = await quotaAllocationService.GetOrderedAsync(ownerKind.Value, grant.TargetEntityId, ct);
            var currentTotal = currentAllocations.Sum(a => a.GrantedBytes);
            var reduceAmount = ComputeClampedReduction(grant.GrantedBytes, currentTotal);

            long oldQuotaBytes = currentTotal;
            long newQuotaBytes;

            if (reduceAmount > 0)
            {
                var change = await quotaAllocationService.ReduceAsync(
                    ownerKind.Value,
                    grant.TargetEntityId,
                    reduceAmount,
                    ct);
                newQuotaBytes = change.NewTotalBytes;
            }
            else
            {
                newQuotaBytes = currentTotal;
            }

            // 3. Lịch sử (append-only, BR-11).
            await db.QuotaHistories.AddAsync(new QuotaHistory
            {
                Id = Guid.NewGuid(),
                AccountId = grant.AccountId,
                QuotaRequestId = grant.QuotaRequestId,
                EventType = QuotaHistoryEventType.TemporaryExpired,
                OldQuotaBytes = oldQuotaBytes,
                NewQuotaBytes = newQuotaBytes,
                Note = $"Thu hồi quota tạm thời hết hạn: {grant.GrantedBytes} byte.",
                OccurredAt = DateTime.UtcNow
            }, ct);

            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);

            return new ExpiredGrantInfo(grant.AccountId, grant.GrantedBytes, grant.QuotaRequestId, ownerKind.Value, grant.TargetEntityId);
        });

        // T-27 + Task 11: gửi notification/email SAU khi strategy.ExecuteAsync đã trả về thành công
        if (expiredInfo != null)
        {
            var requester = await db.Users
                .AsNoTracking()
                .FirstOrDefaultAsync(u => u.Id == expiredInfo.AccountId, ct);

            // Task 11: xác định phạm vi monitor và gọi monitor khoá
            Guid? monitorTenantId = null;
            Guid? monitorDeptId = null;
            switch (expiredInfo.OwnerKind)
            {
                case QuotaOwnerKind.Tenant:
                    monitorTenantId = expiredInfo.TargetEntityId;
                    monitorDeptId = null;
                    break;
                case QuotaOwnerKind.Department:
                    var dept = await db.Departments.AsNoTracking()
                        .FirstOrDefaultAsync(d => d.Id == expiredInfo.TargetEntityId, ct);
                    monitorTenantId = dept?.TenantId;
                    monitorDeptId = expiredInfo.TargetEntityId;
                    break;
                case QuotaOwnerKind.User:
                    var userForMonitor = requester ?? await db.Users.AsNoTracking()
                        .FirstOrDefaultAsync(u => u.Id == expiredInfo.AccountId, ct);
                    monitorTenantId = userForMonitor?.TenantId;
                    monitorDeptId = userForMonitor?.DepartmentId;
                    break;
            }

            LockReevaluationResult lockResult = new(new HashSet<Guid>());
            if (monitorTenantId.HasValue)
            {
                try
                {
                    lockResult = await lockMonitor.ReevaluateAsync(new LockReevaluation(
                        monitorTenantId.Value,
                        monitorDeptId,
                        new[] { new QuotaOwnerRef(expiredInfo.OwnerKind, expiredInfo.TargetEntityId) },
                        true,
                        LockNoticePrefix: "Hạn mức tạm thời đã hết hạn. "), ct);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "LockMonitor sau QuotaGrantExpiry thất bại cho grant {GrantId}.", grantId);
                }
            }

            // Bỏ qua thông báo hết hạn nếu người yêu cầu đã nhận thông báo khoá trong lần gọi này
            if (requester != null && !lockResult.LockNotifiedUserIds.Contains(requester.Id))
            {
                var grant = new QuotaGrant
                {
                    Id = grantId,
                    QuotaRequestId = expiredInfo.QuotaRequestId,
                    AccountId = expiredInfo.AccountId,
                    GrantedBytes = expiredInfo.GrantedBytes
                };

                await quotaNotificationService.NotifyQuotaGrantExpiredAsync(grant, requester, ct);
            }
        }
    }

    /// <summary>
    /// Tính lượng quota cần bớt khi grant hết hạn: kẹp tại tổng hiện tại để tránh quota âm khi admin
    /// đã tay chỉnh xuống thấp hơn GrantedBytes trong khi grant còn hiệu lực.
    /// Tách thành public static để unit test có thể kiểm tra trực tiếp logic này.
    /// </summary>
    public static long ComputeClampedReduction(long grantedBytes, long currentTotal)
        => Math.Min(grantedBytes, currentTotal);

    private static async Task<bool> EntityExistsAsync(AppDbContext db, QuotaOwnerKind kind, Guid entityId, CancellationToken ct)
    {
        return kind switch
        {
            QuotaOwnerKind.Tenant     => await db.Tenants.AnyAsync(t => t.Id == entityId, ct),
            QuotaOwnerKind.Department => await db.Departments.AnyAsync(d => d.Id == entityId, ct),
            QuotaOwnerKind.User       => await db.UserStorageQuotas.AnyAsync(q => q.UserId == entityId, ct),
            _                         => false
        };
    }
}
