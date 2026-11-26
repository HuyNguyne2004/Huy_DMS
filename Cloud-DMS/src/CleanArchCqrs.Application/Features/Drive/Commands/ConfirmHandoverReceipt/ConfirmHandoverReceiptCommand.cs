using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Application.Features.Drive.Commands.ConfirmHandoverReceipt;

public sealed record ConfirmHandoverReceiptCommand(Guid FolderId) : IRequest<Result<ConfirmHandoverReceiptResultDto>>;

public sealed record ConfirmHandoverReceiptResultDto(int MovedFolders, int MovedFiles, long TotalBytes);

public sealed class ConfirmHandoverReceiptCommandHandler(
    IApplicationDbContext db,
    IDriveAccessService driveAccessService,
    IPhysicalMoveService physicalMoveService,
    IStorageServiceFactory storageServiceFactory,
    ICurrentUserService currentUserService,
    ILogger<ConfirmHandoverReceiptCommandHandler> logger)
    : IRequestHandler<ConfirmHandoverReceiptCommand, Result<ConfirmHandoverReceiptResultDto>>
{
    public async Task<Result<ConfirmHandoverReceiptResultDto>> Handle(
        ConfirmHandoverReceiptCommand request,
        CancellationToken cancellationToken)
    {
        var folder = await db.Folders
            .FirstOrDefaultAsync(f => f.Id == request.FolderId, cancellationToken);

        if (folder is null || folder.IsDeleted)
            return Result.Failure<ConfirmHandoverReceiptResultDto>("Thư mục không tồn tại.");

        // Must be the drive owner (personal drive of the current user)
        var currentUserId = currentUserService.UserId;
        if (folder.DriveKind != DriveKind.Personal || folder.DriveOwnerId != currentUserId)
            return Result.Failure<ConfirmHandoverReceiptResultDto>(HandoverMessages.NotOwner);

        if (!folder.IsPendingHandover)
            return Result.Failure<ConfirmHandoverReceiptResultDto>(HandoverMessages.NotPending);

        var drive = await driveAccessService.EnsureCanManageAsync(folder.DriveKind, folder.DriveOwnerId, cancellationToken);

        // Load direct children of the handover folder
        var directChildren = await db.Folders
            .Where(f => f.ParentFolderId == folder.Id && !f.IsDeleted)
            .ToListAsync(cancellationToken);

        // Build list of existing root folder names (excluding the handover folder itself)
        var rootSiblingNames = await db.Folders
            .Where(f => f.ParentFolderId == null
                        && !f.IsDeleted
                        && f.DriveKind == folder.DriveKind
                        && f.DriveOwnerId == folder.DriveOwnerId
                        && f.TenantId == folder.TenantId
                        && f.Id != folder.Id)
            .Select(f => f.Name)
            .ToListAsync(cancellationToken);

        // Move each direct child to root
        var usedNames = new List<string>(rootSiblingNames);
        foreach (var child in directChildren)
        {
            // Resolve name, avoiding collisions with already-taken root names
            var freeName = CleanArchCqrs.Domain.Common.FolderNameRules.NextFreeName(child.Name, usedNames);
            usedNames.Add(freeName);

            // Physical move (provider first, matching MoveFolderCommandHandler order)
            var movedNode = StorageNode.ForFolder(child.Id);
            await physicalMoveService.MoveAsync(movedNode, null, drive, cancellationToken);

            // DB update
            child.ParentFolderId = null;
            child.Name = freeName;
            child.AuthorizationVersion = checked(child.AuthorizationVersion + 1);
        }

        // Count moved files (direct and all descendants of direct children)
        var allFolderIdsInHandover = new HashSet<Guid> { folder.Id };
        foreach (var c in directChildren)
            allFolderIdsInHandover.Add(c.Id);

        // Collect all descendants under handover folder
        var allDescendantFolders = await db.Folders
            .Where(f => f.TenantId == folder.TenantId
                        && f.DriveKind == folder.DriveKind
                        && f.DriveOwnerId == folder.DriveOwnerId
                        && !f.IsDeleted)
            .Select(f => new { f.Id, f.ParentFolderId })
            .ToListAsync(cancellationToken);

        var queue = new Queue<Guid>(directChildren.Select(c => c.Id));
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var desc in allDescendantFolders.Where(f => f.ParentFolderId == current))
            {
                if (allFolderIdsInHandover.Add(desc.Id))
                    queue.Enqueue(desc.Id);
            }
        }

        var movedFiles = await db.FileEntries
            .Where(f => f.TenantId == folder.TenantId
                        && !f.IsDeleted
                        && f.FolderId.HasValue
                        && allFolderIdsInHandover.Contains(f.FolderId!.Value)
                        && f.FolderId != folder.Id)
            .ToListAsync(cancellationToken);

        long totalBytes = movedFiles.Sum(f => f.SizeBytes);

        // Delete the handover folder from providers
        var externalFolders = await db.ExternalFolders
            .Where(ef => ef.NodeKind == ExternalFolderNodeKind.Folder && ef.NodeId == folder.Id)
            .ToListAsync(cancellationToken);

        foreach (var ef in externalFolders)
        {
            var provider = await db.StorageProviders.FindAsync([ef.StorageProviderId], cancellationToken);
            if (provider is not null)
            {
                try
                {
                    var storage = storageServiceFactory.CreateService(provider);
                    await storage.DeleteFolderAsync(ef.ExternalFolderId, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    logger.LogError(ex,
                        "Best-effort DeleteFolderAsync failed for handover folder {ExternalFolderId}.",
                        ef.ExternalFolderId);
                }
            }
        }

        // Remove ExternalFolder records then the Folder record itself
        db.ExternalFolders.RemoveRange(externalFolders);
        db.Folders.Remove(folder);

        // Write audit log
        db.AuditLogs.Add(new AuditLog
        {
            TenantId = folder.TenantId,
            UserId = currentUserId,
            Action = "CONFIRM_HANDOVER_RECEIPT",
            EntityName = nameof(Folder),
            EntityId = folder.Id,
            Details = $"Xác nhận tiếp nhận thư mục bàn giao. Đã di chuyển {directChildren.Count} thư mục con ra gốc drive."
        });

        await db.SaveChangesAsync(cancellationToken);

        return Result.Success(new ConfirmHandoverReceiptResultDto(
            directChildren.Count,
            movedFiles.Count,
            totalBytes));
    }
}
