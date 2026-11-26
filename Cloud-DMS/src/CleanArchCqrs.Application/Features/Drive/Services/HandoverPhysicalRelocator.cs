using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Application.Features.Drive.Services;

/// <inheritdoc cref="IHandoverPhysicalRelocator"/>
public sealed class HandoverPhysicalRelocator(
    IApplicationDbContext db,
    IPhysicalMoveService physicalMoveService,
    IStorageServiceFactory storageServiceFactory,
    IExternalFolderService externalFolderService,
    ILogger<HandoverPhysicalRelocator> logger) : IHandoverPhysicalRelocator
{
    public async Task<HandoverRelocationOutcome> RelocateAsync(HandoverRelocationRequest request, CancellationToken ct)
    {
        int moved = 0;
        int failed = 0;

        // Đích cho thư mục và file lẻ — drive kho chung của phòng ban
        var deptSharedDrive = new DriveRef(DriveKind.DepartmentShared, request.DepartmentId, request.TenantId, request.DepartmentId);

        // Đích là HandoverFolderId nếu có, ngược lại là gốc kho chung
        StorageNode destNode = request.HandoverFolderId.HasValue
            ? StorageNode.ForFolder(request.HandoverFolderId.Value)
            : StorageNode.DriveRoot(DriveKind.DepartmentShared, request.DepartmentId);

        // ── 1. Di chuyển các thư mục gốc ──────────────────────────────────────────
        foreach (var folderId in request.RootFolderIdsToMove)
        {
            try
            {
                await physicalMoveService.MoveAsync(
                    StorageNode.ForFolder(folderId),
                    destNode,
                    deptSharedDrive,
                    ct);
                moved++;
            }
            catch (Exception ex)
            {
                failed++;
                logger.LogWarning(ex, "HandoverPhysicalRelocator: di chuyển thư mục {FolderId} thất bại.", folderId);
            }
        }

        // ── 2. Di chuyển file lẻ ─────────────────────────────────────────────────
        var looseFiles = await db.FileEntries
            .AsNoTracking()
            .Where(f => request.LooseFileIdsToMove.Contains(f.Id) && f.StorageProviderId != null)
            .ToListAsync(ct);

        foreach (var file in looseFiles)
        {
            try
            {
                // Tìm ExternalFolder của dest trên cùng provider với file
                string? destExternalId;
                if (request.HandoverFolderId.HasValue)
                {
                    var extHandover = await db.ExternalFolders.AsNoTracking()
                        .FirstOrDefaultAsync(ef =>
                            ef.NodeId == request.HandoverFolderId.Value &&
                            ef.NodeKind == ExternalFolderNodeKind.Folder &&
                            ef.StorageProviderId == file.StorageProviderId!.Value,
                            ct);
                    destExternalId = extHandover?.ExternalFolderId;
                }
                else
                {
                    var provider = await db.StorageProviders.AsNoTracking()
                        .FirstOrDefaultAsync(p => p.Id == file.StorageProviderId!.Value, ct);
                    if (provider is null) continue;
                    var storage = storageServiceFactory.CreateService(provider);
                    destExternalId = await externalFolderService.EnsureFolderAsync(
                        provider, storage,
                        StorageNode.DriveRoot(DriveKind.DepartmentShared, request.DepartmentId),
                        ct);
                }

                if (destExternalId is null) continue;

                var fileProvider = await db.StorageProviders.AsNoTracking()
                    .FirstOrDefaultAsync(p => p.Id == file.StorageProviderId!.Value, ct);
                if (fileProvider is null) continue;

                var fileStorage = storageServiceFactory.CreateService(fileProvider);
                await fileStorage.MoveItemAsync(file.StorageKey, destExternalId, ct);
                moved++;
            }
            catch (Exception ex)
            {
                failed++;
                logger.LogWarning(ex, "HandoverPhysicalRelocator: di chuyển file lẻ {FileId} thất bại.", file.Id);
            }
        }

        // ── 3. Di chuyển file đã chia sẻ ────────────────────────────────────────
        var sharedFiles = await db.FileEntries
            .AsNoTracking()
            .Where(f => request.SharedFileIds.Contains(f.Id) && f.StorageProviderId != null)
            .ToListAsync(ct);

        foreach (var file in sharedFiles)
        {
            try
            {
                var provider = await db.StorageProviders.AsNoTracking()
                    .FirstOrDefaultAsync(p => p.Id == file.StorageProviderId!.Value, ct);
                if (provider is null) continue;

                var storage = storageServiceFactory.CreateService(provider);

                // Đích: nếu file có thư mục cha → EnsureFolderAsync cho thư mục đó,
                // ngược lại → gốc kho chung phòng ban (Spec 3)
                string destParentId;
                if (file.FolderId.HasValue)
                {
                    destParentId = await externalFolderService.EnsureFolderAsync(
                        provider, storage,
                        StorageNode.ForFolder(file.FolderId.Value),
                        ct);
                }
                else
                {
                    destParentId = await externalFolderService.EnsureFolderAsync(
                        provider, storage,
                        StorageNode.DriveRoot(DriveKind.DepartmentShared, request.DepartmentId),
                        ct);
                }

                await storage.MoveItemAsync(file.StorageKey, destParentId, ct);
                moved++;
            }
            catch (Exception ex)
            {
                failed++;
                logger.LogWarning(ex, "HandoverPhysicalRelocator: di chuyển file đã chia sẻ {FileId} thất bại.", file.Id);
            }
        }

        // ── 4. Xoá thư mục gốc TP cũ ────────────────────────────────────────────
        bool oldRootDeleted = false;
        if (request.DeleteOldAdminRoot && failed == 0)
        {
            // Tìm tất cả ExternalFolder của UserRoot(OldAdminId)
            var userRootMappings = await db.ExternalFolders
                .Where(ef =>
                    ef.TenantId == request.TenantId &&
                    ef.NodeKind == ExternalFolderNodeKind.UserRoot &&
                    ef.NodeId == request.OldAdminId)
                .ToListAsync(ct);

            foreach (var mapping in userRootMappings)
            {
                try
                {
                    var provider = await db.StorageProviders.AsNoTracking()
                        .FirstOrDefaultAsync(p => p.Id == mapping.StorageProviderId, ct);
                    if (provider is null) continue;

                    var storage = storageServiceFactory.CreateService(provider);
                    await storage.DeleteFolderAsync(mapping.ExternalFolderId, ct);

                    // Xoá bản ghi ExternalFolder sau khi xoá trên provider
                    db.ExternalFolders.Remove(mapping);
                    oldRootDeleted = true;
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex,
                        "HandoverPhysicalRelocator: xoá thư mục gốc TP cũ trên provider {ProviderId} thất bại.",
                        mapping.StorageProviderId);
                }
            }

            // Lưu xoá ExternalFolder rows
            if (oldRootDeleted)
            {
                try
                {
                    await db.SaveChangesAsync(ct);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "HandoverPhysicalRelocator: SaveChanges sau khi xoá ExternalFolder UserRoot thất bại.");
                }
            }
        }

        return new HandoverRelocationOutcome(moved, failed, oldRootDeleted);
    }
}
