using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Application.Features.Drive.Services;

/// <inheritdoc cref="IPhysicalMoveService"/>
public sealed class PhysicalMoveService(
    IApplicationDbContext db,
    IExternalFolderService externalFolderService,
    IStorageServiceFactory storageServiceFactory,
    ILogger<PhysicalMoveService> logger) : IPhysicalMoveService
{
    private const string MoveFailedMessage = "Không thể di chuyển trên kho lưu trữ, vui lòng thử lại.";

    public async Task MoveAsync(StorageNode moved, StorageNode? newParent, DriveRef drive, CancellationToken ct)
    {
        // Load all ExternalFolder rows for the moved node
        var externalFolders = await db.ExternalFolders
            .Where(ef => ef.TenantId == drive.TenantId && ef.NodeKind == moved.Kind && ef.NodeId == moved.Id)
            .ToListAsync(ct);

        if (externalFolders.Count == 0)
            return; // No physical copies, nothing to do

        // Track what was successfully moved so we can revert
        var movedOn = new List<(Guid providerId, string movedItemId, string oldParentId)>();

        foreach (var externalFolder in externalFolders)
        {
            var provider = await db.StorageProviders
                .AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == externalFolder.StorageProviderId, ct);

            if (provider is null)
                continue;

            var storageService = storageServiceFactory.CreateService(provider);

            string newParentPhysicalId;
            if (newParent is null)
            {
                var rootNode = StorageNode.DriveRoot(drive.Kind, drive.OwnerId);
                newParentPhysicalId = await externalFolderService.EnsureFolderAsync(provider, storageService, rootNode, ct);
            }
            else
            {
                newParentPhysicalId = await externalFolderService.EnsureFolderAsync(provider, storageService, newParent, ct);
            }

            // Determine old parent physical ID for potential revert
            string oldParentId = string.Empty;
            if (moved.Kind == ExternalFolderNodeKind.Folder)
            {
                var movedFolderInDb = await db.Folders.AsNoTracking()
                    .FirstOrDefaultAsync(f => f.Id == moved.Id, ct);
                if (movedFolderInDb?.ParentFolderId.HasValue == true)
                {
                    var parentNode = StorageNode.ForFolder(movedFolderInDb.ParentFolderId.Value);
                    oldParentId = await externalFolderService.FindAsync(provider.Id, parentNode, ct) ?? string.Empty;
                }
                else if (movedFolderInDb != null)
                {
                    var rootNode = StorageNode.DriveRoot(drive.Kind, drive.OwnerId);
                    oldParentId = await externalFolderService.FindAsync(provider.Id, rootNode, ct) ?? string.Empty;
                }
            }

            try
            {
                await storageService.MoveItemAsync(externalFolder.ExternalFolderId, newParentPhysicalId, ct);
                movedOn.Add((provider.Id, externalFolder.ExternalFolderId, oldParentId));
            }
            catch (Exception moveEx)
            {
                logger.LogWarning(moveEx, "Failed to move {NodeId} on provider {ProviderId}", moved.Id, provider.Id);

                // Attempt to revert already-moved providers
                foreach (var (revertProviderId, itemId, oldParent) in movedOn)
                {
                    if (string.IsNullOrEmpty(oldParent))
                    {
                        logger.LogError(
                            "Cannot revert move of {ItemId} on provider {ProviderId}: old parent unknown. Manual intervention required for {NodeId}.",
                            itemId, revertProviderId, moved.Id);
                        continue;
                    }

                    try
                    {
                        var revertProvider = await db.StorageProviders.AsNoTracking()
                            .FirstOrDefaultAsync(p => p.Id == revertProviderId, ct);
                        if (revertProvider is null) continue;
                        var revertStorage = storageServiceFactory.CreateService(revertProvider);
                        await revertStorage.MoveItemAsync(itemId, oldParent, ct);
                    }
                    catch (Exception revertEx)
                    {
                        logger.LogError(revertEx,
                            "CRITICAL: Failed to revert move of {ItemId} on provider {ProviderId} after partial move failure. NodeId={NodeId}.",
                            itemId, revertProviderId, moved.Id);
                    }
                }

                throw new BusinessRuleException(MoveFailedMessage);
            }
        }
    }
}
