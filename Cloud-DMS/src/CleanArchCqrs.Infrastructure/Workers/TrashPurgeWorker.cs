using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Common;
using CleanArchCqrs.Domain.Enums;
using CleanArchCqrs.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Infrastructure.Workers;

/// <summary>
/// Background worker that permanently purges top-level trashed items older than
/// <see cref="DriveDefaults.TrashRetentionDays"/> days.
/// Runs every hour, processes at most 100 items per tick.
/// </summary>
public sealed class TrashPurgeWorker(IServiceScopeFactory scopes, ILogger<TrashPurgeWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        do
        {
            try { await ProcessAsync(DateTime.UtcNow, stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError(ex, "Trash purge processing failed."); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>
    /// Public for unit-test access. Returns the count of successfully purged items.
    /// </summary>
    public async Task<int> ProcessAsync(DateTime nowUtc, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var migrationLease = await CleanArchCqrs.Infrastructure.StorageMigrations.MigrationOperationGate.WorkerAsync(scope.ServiceProvider, ct);
        if (migrationLease is null) return 0;
        ct = CleanArchCqrs.Infrastructure.StorageMigrations.MigrationOperationGate.Cancellation(migrationLease, ct);
        var trashService = scope.ServiceProvider.GetRequiredService<IDriveTrashService>();

        var cutoff = nowUtc.AddDays(-DriveDefaults.TrashRetentionDays);

        // Collect top-level trashed folders
        var folderIds = await db.Folders.AsNoTracking()
            .Where(f => f.IsDeleted && f.TrashedWithFolderId == null && f.DeletedAt <= cutoff)
            .OrderBy(f => f.DeletedAt).ThenBy(f => f.Id)
            .Select(f => f.Id)
            .Take(100)
            .ToListAsync(ct);

        // Collect top-level trashed files (fill remaining quota up to 100 total)
        var remaining = 100 - folderIds.Count;
        var fileIds = remaining > 0
            ? await db.FileEntries.AsNoTracking()
                .Where(f => f.Lifecycle == FileLifecycle.Binned && f.TrashedWithFolderId == null && f.DeletedAt <= cutoff)
                .OrderBy(f => f.DeletedAt).ThenBy(f => f.Id)
                .Select(f => f.Id)
                .Take(remaining)
                .ToListAsync(ct)
            : new List<Guid>();

        int purged = 0;

        foreach (var folderId in folderIds)
        {
            try
            {
                await trashService.PurgeFolderAsync(folderId, ct);
                purged++;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Trash purge will be retried for folder {FolderId}.", folderId);
            }
        }

        foreach (var fileId in fileIds)
        {
            try
            {
                await trashService.PurgeFileAsync(fileId, ct);
                purged++;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Trash purge will be retried for file {FileId}.", fileId);
            }
        }

        return purged;
    }
}
