using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.SystemAdmin.Services;
using CleanArchCqrs.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Infrastructure.Workers;

/// <summary>
/// Background worker đọc lại dung lượng thật từ nhà cung cấp định kỳ (mỗi 1 giờ)
/// và gọi <see cref="IStorageProviderAlertMonitor.ReevaluateAsync"/> sau khi cập nhật.
/// </summary>
public sealed class StorageCapacitySyncWorker(IServiceScopeFactory scopes, ILogger<StorageCapacitySyncWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        do
        {
            try { await ProcessAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError(ex, "StorageCapacitySync processing failed."); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>
    /// Public for unit-test access. Returns the count of providers successfully updated.
    /// </summary>
    public async Task<int> ProcessAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var migrationLease = await CleanArchCqrs.Infrastructure.StorageMigrations.MigrationOperationGate.WorkerAsync(scope.ServiceProvider, ct);
        if (migrationLease is null) return 0;
        ct = CleanArchCqrs.Infrastructure.StorageMigrations.MigrationOperationGate.Cancellation(migrationLease, ct);
        var storageServiceFactory = scope.ServiceProvider.GetRequiredService<IStorageServiceFactory>();
        var alertMonitor = scope.ServiceProvider.GetRequiredService<IStorageProviderAlertMonitor>();

        var providers = await db.StorageProviders
            .Where(p => p.IsActive)
            .ToListAsync(ct);

        int updated = 0;

        foreach (var provider in providers)
        {
            try
            {
                var service = storageServiceFactory.CreateService(provider);
                var quota = await service.GetProviderQuotaAsync(ct);

                provider.TotalCapacityBytes = quota.TotalCapacityBytes;
                provider.ExternalUsedBytes = ProviderCapacity.ExternalUsedFrom(quota.UsedCapacityBytes, provider.UsedCapacityBytes + provider.MigrationRetainedBytes);
                // Giu lai gia tri cu khi provider khong tra ve, de khong xoa thong tin dang co.
                provider.AccountEmail = quota.AccountEmail ?? provider.AccountEmail;
                provider.LastSyncAt = DateTime.UtcNow;

                await db.SaveChangesAsync(ct);
                updated++;

                await alertMonitor.ReevaluateAsync(provider.Id, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "StorageCapacitySync failed for provider {ProviderId} ({ProviderName}).",
                    provider.Id, provider.Name);
            }
        }

        return updated;
    }
}
