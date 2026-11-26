using System.Text.Json;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.DTOs;
using CleanArchCqrs.Application.Features.Quota.Locking;
using CleanArchCqrs.Application.Features.SystemAdmin.Services;
using CleanArchCqrs.Domain.Common;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Application.Features.Drive.Services;

/// <summary>
/// Triển khai IDriveTrashService: xoá, khôi phục, purge, liệt kê thùng rác.
/// </summary>
public sealed class DriveTrashService(
    IApplicationDbContext db,
    IPhysicalMoveService physicalMoveService,
    IQuotaReleaseWriter quotaReleaseWriter,
    IStorageServiceFactory storageServiceFactory,
    IStorageProviderAlertMonitor alertMonitor,
    IQuotaLockMonitor lockMonitor,
    ILogger<DriveTrashService> logger) : IDriveTrashService
{
    // -----------------------------------------------------------------------
    // TrashFolder
    // -----------------------------------------------------------------------
    public async Task TrashFolderAsync(Guid folderId, Guid actorUserId, CancellationToken ct)
    {
        var folder = await db.Folders.IgnoreQueryFilters()
            .FirstOrDefaultAsync(f => f.Id == folderId, ct)
            ?? throw new Common.Exceptions.BusinessRuleException("Thư mục không tồn tại.");

        if (folder.IsDeleted)
            throw new Common.Exceptions.BusinessRuleException("Thư mục đã ở trong thùng rác.");

        var now = DateTime.UtcNow;

        // Mark the folder itself
        folder.IsDeleted = true;
        folder.DeletedAt = now;
        folder.DeletedByUserId = actorUserId;
        folder.TrashedWithFolderId = null;

        // Collect all descendant folders
        var allFolders = await db.Folders.IgnoreQueryFilters()
            .Where(f => f.DriveKind == folder.DriveKind && f.DriveOwnerId == folder.DriveOwnerId
                        && f.TenantId == folder.TenantId)
            .Select(f => new { f.Id, f.ParentFolderId, f.IsDeleted })
            .ToListAsync(ct);

        var descendants = new HashSet<Guid>();
        CollectDescendants(folderId, allFolders.Select(f => (f.Id, f.ParentFolderId)).ToList(), descendants);

        // Mark descendant folders that are NOT already deleted
        if (descendants.Count > 0)
        {
            var descFolders = await db.Folders.IgnoreQueryFilters()
                .Where(f => descendants.Contains(f.Id))
                .ToListAsync(ct);

            foreach (var df in descFolders.Where(f => !f.IsDeleted))
            {
                df.IsDeleted = true;
                df.DeletedAt = now;
                df.DeletedByUserId = actorUserId;
                df.TrashedWithFolderId = folderId;
            }
            // Descendants that were ALREADY deleted keep their TrashedWithFolderId unchanged
        }

        // Mark descendant files
        var allDescendantFolderIds = descendants.Append(folderId).ToList();
        var files = await db.FileEntries.IgnoreQueryFilters()
            .Where(f => f.TenantId == folder.TenantId
                        && f.FolderId.HasValue
                        && allDescendantFolderIds.Contains(f.FolderId!.Value)
                        && f.Lifecycle == FileLifecycle.Active)
            .ToListAsync(ct);

        foreach (var file in files)
        {
            file.Lifecycle = FileLifecycle.Binned;
            file.IsDeleted = true;
            file.DeletedAt = now;
            file.DeletedByUserId = actorUserId;
            file.AuthorizationVersion = checked(file.AuthorizationVersion + 1);
            file.ActiveSearchGenerationId = null;
            file.TrashedWithFolderId = folderId;

            db.DocumentOutboxMessages.Add(new DocumentOutboxMessage
            {
                TenantId = folder.TenantId,
                FileId = file.Id,
                DocumentVersion = file.DocumentVersion,
                EventType = "DocumentBinned",
                IdempotencyKey = $"trash-folder:{folderId}:file:{file.Id}",
                Payload = JsonSerializer.Serialize(new { file.Id, file.DocumentVersion, file.AuthorizationVersion })
            });
        }

        await db.SaveChangesAsync(ct);
    }

    // -----------------------------------------------------------------------
    // RestoreFolder
    // -----------------------------------------------------------------------
    public async Task<Folder> RestoreFolderAsync(Guid folderId, CancellationToken ct)
    {
        var folder = await db.Folders.IgnoreQueryFilters()
            .FirstOrDefaultAsync(f => f.Id == folderId, ct)
            ?? throw new Common.Exceptions.BusinessRuleException("Thư mục không tồn tại.");

        if (!folder.IsDeleted)
            throw new Common.Exceptions.BusinessRuleException("Thư mục không ở trong thùng rác.");

        if (folder.TrashedWithFolderId != null)
            throw new Common.Exceptions.BusinessRuleException("Thư mục này bị xoá cùng thư mục cha, không thể khôi phục độc lập.");

        var drive = new DriveRef(folder.DriveKind, folder.DriveOwnerId, folder.TenantId, folder.DepartmentId);

        // Check parent
        bool needsPhysicalMove = false;
        if (folder.ParentFolderId.HasValue)
        {
            var parent = await db.Folders.IgnoreQueryFilters()
                .AsNoTracking()
                .FirstOrDefaultAsync(f => f.Id == folder.ParentFolderId.Value, ct);
            if (parent is null || parent.IsDeleted)
            {
                folder.ParentFolderId = null;
                needsPhysicalMove = true;
            }
        }

        // Handle name clash at restore destination
        if (needsPhysicalMove || !folder.ParentFolderId.HasValue)
        {
            var siblingNames = await db.Folders.IgnoreQueryFilters()
                .Where(f => f.TenantId == folder.TenantId
                            && f.DriveKind == folder.DriveKind
                            && f.DriveOwnerId == folder.DriveOwnerId
                            && f.ParentFolderId == null
                            && !f.IsDeleted
                            && f.Id != folderId)
                .Select(f => f.Name)
                .ToListAsync(ct);

            folder.Name = FolderNameRules.NextFreeName(folder.Name, siblingNames);
        }
        else
        {
            // IMPORTANT 7: Parent is alive — check for sibling name clash under the same parent
            var siblingNames = await db.Folders.IgnoreQueryFilters()
                .Where(f => f.ParentFolderId == folder.ParentFolderId && !f.IsDeleted && f.Id != folder.Id)
                .Select(f => f.Name)
                .ToListAsync(ct);

            folder.Name = FolderNameRules.NextFreeName(folder.Name, siblingNames);
        }

        folder.IsDeleted = false;
        folder.DeletedAt = null;
        folder.DeletedByUserId = null;
        folder.TrashedWithFolderId = null;

        // Restore items trashed with this folder
        var childFolders = await db.Folders.IgnoreQueryFilters()
            .Where(f => f.TrashedWithFolderId == folderId)
            .ToListAsync(ct);

        foreach (var cf in childFolders)
        {
            cf.IsDeleted = false;
            cf.DeletedAt = null;
            cf.DeletedByUserId = null;
            cf.TrashedWithFolderId = null;
        }

        var childFiles = await db.FileEntries.IgnoreQueryFilters()
            .Where(f => f.TrashedWithFolderId == folderId)
            .ToListAsync(ct);

        foreach (var file in childFiles)
        {
            file.Lifecycle = FileLifecycle.Active;
            file.IsDeleted = false;
            file.DeletedAt = null;
            file.DeletedByUserId = null;
            file.TrashedWithFolderId = null;
            file.AuthorizationVersion = checked(file.AuthorizationVersion + 1);

            db.DocumentOutboxMessages.Add(new DocumentOutboxMessage
            {
                TenantId = folder.TenantId,
                FileId = file.Id,
                DocumentVersion = file.DocumentVersion,
                EventType = "DocumentRestored",
                IdempotencyKey = $"restore-folder:{folderId}:file:{file.Id}",
                Payload = JsonSerializer.Serialize(new { file.Id, file.DocumentVersion, file.AuthorizationVersion })
            });
        }

        await db.SaveChangesAsync(ct);

        if (needsPhysicalMove)
        {
            // IMPORTANT 7: Use CancellationToken.None and best-effort — DB already committed above
            try
            {
                await physicalMoveService.MoveAsync(
                    StorageNode.ForFolder(folderId),
                    null,
                    drive,
                    CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Best-effort physical move to drive root failed for restored folder {FolderId}.", folderId);
            }
        }

        return folder;
    }

    // -----------------------------------------------------------------------
    // PurgeFolder
    // -----------------------------------------------------------------------
    public async Task PurgeFolderAsync(Guid folderId, CancellationToken ct)
    {
        var folder = await db.Folders.IgnoreQueryFilters()
            .FirstOrDefaultAsync(f => f.Id == folderId, ct)
            ?? throw new Common.Exceptions.BusinessRuleException("Thư mục không tồn tại.");

        if (!folder.IsDeleted)
            throw new Common.Exceptions.BusinessRuleException("Thư mục chưa ở trong thùng rác.");

        if (folder.TrashedWithFolderId != null)
            throw new Common.Exceptions.BusinessRuleException("Chỉ có thể purge thư mục ở tầng trên cùng của thùng rác.");

        var drive = new DriveRef(folder.DriveKind, folder.DriveOwnerId, folder.TenantId, folder.DepartmentId);

        // Collect full subtree
        var allFolders = await db.Folders.IgnoreQueryFilters()
            .Where(f => f.DriveKind == folder.DriveKind && f.DriveOwnerId == folder.DriveOwnerId
                        && f.TenantId == folder.TenantId)
            .Select(f => new { f.Id, f.ParentFolderId, f.IsDeleted, f.TrashedWithFolderId, f.DeletedAt })
            .ToListAsync(ct);

        var subtree = new HashSet<Guid> { folderId };
        CollectDescendants(folderId, allFolders.Select(f => (f.Id, (Guid?)f.ParentFolderId)).ToList(), subtree);

        // Step 2: Rescue independently-trashed children (IsDeleted && TrashedWithFolderId == null)
        var independentlyTrashed = allFolders
            .Where(f => subtree.Contains(f.Id) && f.Id != folderId
                        && f.IsDeleted && f.TrashedWithFolderId == null)
            .Select(f => f.Id)
            .ToHashSet();

        // Also collect their subtrees (they and their children should be excluded from purge)
        var rescuedSet = new HashSet<Guid>(independentlyTrashed);
        foreach (var rid in independentlyTrashed.ToList())
        {
            var subRescued = new HashSet<Guid>();
            CollectDescendants(rid, allFolders.Select(f => (f.Id, (Guid?)f.ParentFolderId)).ToList(), subRescued);
            foreach (var sid in subRescued) rescuedSet.Add(sid);
        }

        // Physically move independently trashed folders to drive root and clear their parent
        foreach (var rid in independentlyTrashed)
        {
            var rFolder = await db.Folders.IgnoreQueryFilters()
                .FirstOrDefaultAsync(f => f.Id == rid, ct);
            if (rFolder is null) continue;
            rFolder.ParentFolderId = null;
            // Keep IsDeleted=true, DeletedAt unchanged, TrashedWithFolderId already null
        }

        // Subtree to purge = subtree minus rescued
        var purgeFolderIds = subtree.Except(rescuedSet).ToHashSet();

        // CRITICAL 2: Only include files that should be purged — exclude already-purging/purged,
        // and rescue independently-binned files that have their own 30-day countdown in trash.
        var allSubtreeFiles = await db.FileEntries.IgnoreQueryFilters()
            .Where(f => f.TenantId == folder.TenantId
                        && f.FolderId.HasValue
                        && purgeFolderIds.Contains(f.FolderId!.Value)
                        && f.Lifecycle != FileLifecycle.Purging
                        && f.Lifecycle != FileLifecycle.Purged)
            .ToListAsync(ct);

        // Rescue files binned independently (TrashedWithFolderId == null && Lifecycle == Binned):
        // detach from purge subtree, keep Lifecycle=Binned so they remain in trash as separate items.
        foreach (var rf in allSubtreeFiles
            .Where(f => f.Lifecycle == FileLifecycle.Binned && f.TrashedWithFolderId == null))
        {
            rf.FolderId = null;
        }

        // Purge: Active files in subtree + files binned together with this folder
        var purgeFiles = allSubtreeFiles
            .Where(f => f.Lifecycle == FileLifecycle.Active
                        || (f.Lifecycle == FileLifecycle.Binned && f.TrashedWithFolderId == folderId))
            .ToList();

        // CRITICAL 1: Set QuotaReleasedAt BEFORE SaveChangesAsync to prevent double-release on retry
        // Chỉ gọi ReleaseAsync cho file mà lần purge này vừa set QuotaReleasedAt (trước đó == null)
        var releaseFiles = purgeFiles.Where(f => !f.QuotaReleasedAt.HasValue).ToList();
        foreach (var file in purgeFiles)
        {
            file.Lifecycle = FileLifecycle.Purging;
            if (!file.QuotaReleasedAt.HasValue)
                file.QuotaReleasedAt = DateTimeOffset.UtcNow;

            db.DocumentOutboxMessages.Add(new DocumentOutboxMessage
            {
                TenantId = folder.TenantId,
                FileId = file.Id,
                DocumentVersion = file.DocumentVersion,
                EventType = "DocumentDeleted",
                IdempotencyKey = $"purge-folder:{folderId}:file:{file.Id}",
                Payload = JsonSerializer.Serialize(new { file.Id, file.DocumentVersion })
            });
        }

        // Step 4: Read external folder mappings before deleting rows
        var externalMappings = await db.ExternalFolders.IgnoreQueryFilters()
            .Where(ef => purgeFolderIds.Contains(ef.NodeId)
                         && ef.NodeKind == ExternalFolderNodeKind.Folder)
            .Select(ef => new { ef.StorageProviderId, ef.ExternalFolderId })
            .ToListAsync(ct);

        // Delete ExternalFolder rows and Folder rows for purge set
        var externalFolderRows = await db.ExternalFolders.IgnoreQueryFilters()
            .Where(ef => purgeFolderIds.Contains(ef.NodeId) && ef.NodeKind == ExternalFolderNodeKind.Folder)
            .ToListAsync(ct);
        db.ExternalFolders.RemoveRange(externalFolderRows);

        var folderRows = await db.Folders.IgnoreQueryFilters()
            .Where(f => purgeFolderIds.Contains(f.Id))
            .ToListAsync(ct);
        db.Folders.RemoveRange(folderRows);

        // IMPORTANT 8: Single SaveChangesAsync — batches rescued re-parent + purge marks
        // CRITICAL 1: Must precede ReleaseAsync to prevent double-release on retry
        await db.SaveChangesAsync(ct);

        // Physical moves for rescued folders (best-effort, after single save)
        foreach (var rid in independentlyTrashed)
        {
            try
            {
                await physicalMoveService.MoveAsync(StorageNode.ForFolder(rid), null, drive, CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to physically rescue folder {FolderId} to drive root before purge.", rid);
            }
        }

        // CRITICAL 1: Release quota AFTER SaveChanges (QuotaReleasedAt already set above guards retries)
        foreach (var file in releaseFiles)
            await quotaReleaseWriter.ReleaseAsync(file, ct);

        // Task 8: đánh giá lại cảnh báo dung lượng sau khi trả quota (best-effort)
        var releasedProviderIds = releaseFiles
            .Where(f => f.StorageProviderId.HasValue)
            .Select(f => f.StorageProviderId!.Value)
            .Distinct();
        foreach (var pid in releasedProviderIds)
        {
            try { await alertMonitor.ReevaluateAsync(pid, CancellationToken.None); }
            catch (Exception ex) { logger.LogWarning(ex, "ReevaluateAsync sau PurgeFolder thất bại cho provider {ProviderId}.", pid); }
        }

        // Task 11: kiểm tra mở khoá sau khi purge trả lại quota (best-effort, không tạo khoá mới)
        try
        {
            await lockMonitor.ReevaluateAsync(new LockReevaluation(
                folder.TenantId,
                null,
                Array.Empty<QuotaOwnerRef>(),
                false), CancellationToken.None);
        }
        catch (Exception ex) { logger.LogWarning(ex, "LockMonitor sau PurgeFolder thất bại."); }

        // Best-effort physical delete
        foreach (var mapping in externalMappings)
        {
            try
            {
                var provider = await db.StorageProviders.AsNoTracking()
                    .FirstOrDefaultAsync(p => p.Id == mapping.StorageProviderId, CancellationToken.None);
                if (provider is null) continue;
                var storage = storageServiceFactory.CreateService(provider);
                await storage.DeleteFolderAsync(mapping.ExternalFolderId, CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Best-effort DeleteFolderAsync failed for external folder {ExternalFolderId}.", mapping.ExternalFolderId);
            }
        }
    }

    // -----------------------------------------------------------------------
    // PurgeFile
    // -----------------------------------------------------------------------
    public async Task PurgeFileAsync(Guid fileId, CancellationToken ct)
    {
        var file = await db.FileEntries.IgnoreQueryFilters()
            .FirstOrDefaultAsync(f => f.Id == fileId, ct)
            ?? throw new Common.Exceptions.BusinessRuleException("Tệp không tồn tại.");

        if (file.Lifecycle != FileLifecycle.Binned)
            throw new Common.Exceptions.BusinessRuleException("Tệp phải ở trạng thái Binned trước khi purge.");

        if (file.TrashedWithFolderId != null)
            throw new Common.Exceptions.BusinessRuleException("Chỉ có thể purge tệp ở tầng trên cùng của thùng rác.");

        file.Lifecycle = FileLifecycle.Purging;
        // CRITICAL 1: Set QuotaReleasedAt BEFORE SaveChangesAsync to prevent double-release on retry
        // Chỉ gọi ReleaseAsync nếu lần purge này vừa set QuotaReleasedAt (trước đó == null)
        bool shouldRelease = !file.QuotaReleasedAt.HasValue;
        if (!file.QuotaReleasedAt.HasValue)
            file.QuotaReleasedAt = DateTimeOffset.UtcNow;

        db.DocumentOutboxMessages.Add(new DocumentOutboxMessage
        {
            TenantId = file.TenantId,
            FileId = file.Id,
            DocumentVersion = file.DocumentVersion,
            EventType = "DocumentDeleted",
            IdempotencyKey = $"purge-file:{fileId}",
            Payload = JsonSerializer.Serialize(new { file.Id, file.DocumentVersion })
        });

        await db.SaveChangesAsync(ct);

        // CRITICAL 1: Release quota AFTER SaveChanges (QuotaReleasedAt already set above guards retries)
        if (shouldRelease)
        {
            await quotaReleaseWriter.ReleaseAsync(file, ct);

            // Task 8: đánh giá lại cảnh báo dung lượng sau khi trả quota (best-effort)
            if (file.StorageProviderId.HasValue)
            {
                try { await alertMonitor.ReevaluateAsync(file.StorageProviderId.Value, CancellationToken.None); }
                catch (Exception ex) { logger.LogWarning(ex, "ReevaluateAsync sau PurgeFile thất bại cho provider {ProviderId}.", file.StorageProviderId.Value); }
            }

            // Task 11: kiểm tra mở khoá sau khi purge trả lại quota (best-effort, không tạo khoá mới)
            try
            {
                await lockMonitor.ReevaluateAsync(new LockReevaluation(
                    file.TenantId,
                    null,
                    Array.Empty<QuotaOwnerRef>(),
                    false), CancellationToken.None);
            }
            catch (Exception ex) { logger.LogWarning(ex, "LockMonitor sau PurgeFile thất bại."); }
        }
    }

    // -----------------------------------------------------------------------
    // ListAsync
    // -----------------------------------------------------------------------
    public async Task<IReadOnlyList<TrashItemDto>> ListAsync(DriveKind kind, Guid driveOwnerId, DateTime nowUtc, CancellationToken ct)
    {
        // Top-level deleted folders (TrashedWithFolderId == null)
        var trashedFolders = await db.Folders.IgnoreQueryFilters()
            .Where(f => f.DriveKind == kind && f.DriveOwnerId == driveOwnerId
                        && f.IsDeleted && f.TrashedWithFolderId == null)
            .Select(f => new { f.Id, f.Name, f.DeletedAt, f.TenantId })
            .ToListAsync(ct);

        // Top-level binned files (TrashedWithFolderId == null)
        // DriveKind + DriveOwnerId uniquely identifies the drive owner within one tenant,
        // so no TenantId filter is needed and its absence causes no cross-tenant leak.
        var trashedFiles = await db.FileEntries.IgnoreQueryFilters()
            // Giu ca Purging: da bam xoa vinh vien nhung cloud chua xoa xong, tep van chiem dung
            // luong that. Loai no ra thi nguoi dung thay tep bien mat ngay va tin la da xong —
            // dung cach nay mot loi khien tep ket 29 tieng da khong ai phat hien duoc.
            // Chi Purged (da xoa xong tren cloud) moi duoc bien mat khoi thung rac.
            .Where(f => f.DriveKind == kind && f.DriveOwnerId == driveOwnerId
                        && (f.Lifecycle == FileLifecycle.Binned || f.Lifecycle == FileLifecycle.Purging)
                        && f.TrashedWithFolderId == null)
            .Select(f => new { f.Id, f.Name, f.SizeBytes, f.DeletedAt, f.Lifecycle })
            .ToListAsync(ct);

        // Compute folder sizes: for each trashed folder, sum files in its subtree
        var result = new List<TrashItemDto>();

        foreach (var tf in trashedFolders)
        {
            // Get all folder ids in subtree (including folder itself)
            var allDriveFolders = await db.Folders.IgnoreQueryFilters()
                .Where(f => f.DriveKind == kind && f.DriveOwnerId == driveOwnerId && f.TenantId == tf.TenantId)
                .Select(f => new { f.Id, f.ParentFolderId })
                .ToListAsync(ct);

            var subtree = new HashSet<Guid> { tf.Id };
            CollectDescendants(tf.Id, allDriveFolders.Select(f => (f.Id, (Guid?)f.ParentFolderId)).ToList(), subtree);

            var sizeBytes = await db.FileEntries.IgnoreQueryFilters()
                .Where(f => f.FolderId.HasValue && subtree.Contains(f.FolderId!.Value))
                .SumAsync(f => (long?)f.SizeBytes ?? 0L, ct);

            var deletedAt = tf.DeletedAt ?? nowUtc;
            var daysLeft = Math.Max(0, DriveDefaults.TrashRetentionDays - (int)Math.Floor((nowUtc - deletedAt).TotalDays));

            result.Add(new TrashItemDto(tf.Id, tf.Name, TrashItemKind.Folder, sizeBytes, deletedAt, daysLeft));
        }

        foreach (var ff in trashedFiles)
        {
            var deletedAt = ff.DeletedAt ?? nowUtc;
            var daysLeft = Math.Max(0, DriveDefaults.TrashRetentionDays - (int)Math.Floor((nowUtc - deletedAt).TotalDays));
            result.Add(new TrashItemDto(ff.Id, ff.Name, TrashItemKind.File, ff.SizeBytes, deletedAt, daysLeft,
                CloudDeletePending: ff.Lifecycle == FileLifecycle.Purging));
        }

        return result.OrderByDescending(x => x.DeletedAt).ToList();
    }

    // -----------------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------------
    private static void CollectDescendants(Guid rootId, List<(Guid Id, Guid? ParentFolderId)> all, HashSet<Guid> result)
    {
        var queue = new Queue<Guid>();
        queue.Enqueue(rootId);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var child in all.Where(f => f.ParentFolderId == current))
            {
                if (result.Add(child.Id))
                    queue.Enqueue(child.Id);
            }
        }
    }
}
