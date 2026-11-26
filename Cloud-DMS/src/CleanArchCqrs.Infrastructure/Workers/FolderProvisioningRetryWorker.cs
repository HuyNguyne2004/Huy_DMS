using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Infrastructure.Workers;

/// <summary>
/// T-35 (US-08, mục 9): job định kỳ (10 phút) thử lại tạo folder Drive/OneDrive cho tài khoản có
/// <c>ProvisioningState = Failed</c>. Giãn cách retry nhờ chu kỳ worker (không backoff exponential trong v1).
/// <list type="bullet">
/// <item>Gọi đúng <see cref="IAccountFolderProvisioningService"/> dùng chung với 3 handler tạo account và endpoint
/// retry thủ công — không lặp logic tạo folder.</item>
/// <item>Tối đa 20 tài khoản mỗi vòng, cũ nhất (<c>UpdatedAt ?? CreatedAt</c>) trước; mỗi lần thất bại service
/// cập nhật <c>UpdatedAt</c> nên tài khoản lỗi vĩnh viễn không chiếm chỗ của tài khoản khác.</item>
/// <item>Idempotent: Id folder đã lưu được dùng lại, adapter tìm folder cùng tên trước khi tạo (T-33).</item>
/// </list>
/// </summary>
public sealed class FolderProvisioningRetryWorker(IServiceScopeFactory scopes, ILogger<FolderProvisioningRetryWorker> logger)
    : BackgroundService
{
    public const int BatchSize = 20;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(10));
        do
        {
            try { await ProcessFailedAccountsAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError(ex, "Folder provisioning retry processing failed."); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>public để test gọi trực tiếp 1 vòng xử lý, không cần chờ PeriodicTimer.</summary>
    public async Task ProcessFailedAccountsAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var migrationLease = await CleanArchCqrs.Infrastructure.StorageMigrations.MigrationOperationGate.WorkerAsync(scope.ServiceProvider, ct);
        if (migrationLease is null) return ;
        ct = CleanArchCqrs.Infrastructure.StorageMigrations.MigrationOperationGate.Cancellation(migrationLease, ct);
        var provisioning = scope.ServiceProvider.GetRequiredService<IAccountFolderProvisioningService>();

        var userIds = await db.Users.AsNoTracking()
            .Where(u => u.ProvisioningState == UserProvisioningState.Failed)
            .OrderBy(u => u.UpdatedAt ?? u.CreatedAt).ThenBy(u => u.Id)
            .Select(u => u.Id)
            .Take(BatchSize)
            .ToArrayAsync(ct);

        foreach (var userId in userIds)
        {
            ct.ThrowIfCancellationRequested();
            // Service không ném lỗi provider; kết quả Failed giữ nguyên trạng thái để vòng sau thử lại.
            var outcome = await provisioning.ProvisionAsync(userId, ct);
            if (outcome == FolderProvisioningOutcome.Failed)
            {
                logger.LogWarning("Folder provisioning retry failed again for account {UserId}.", userId);
            }
        }
    }
}
