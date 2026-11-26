using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Application.Features.Drive.DTOs;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Application.Features.Drive.Commands.MoveFolder;

public sealed class MoveFolderCommandHandler(
    IApplicationDbContext db,
    IDriveAccessService driveAccessService,
    IDepartmentAuthority departmentAuthority,
    IPhysicalMoveService physicalMoveService,
    ILogger<MoveFolderCommandHandler> logger,
    IHandoverLockGuard lockGuard) : IRequestHandler<MoveFolderCommand, Result<FolderDto>>
{
    public async Task<Result<FolderDto>> Handle(MoveFolderCommand request, CancellationToken cancellationToken)
    {
        var folder = await db.Folders
            .FirstOrDefaultAsync(f => f.Id == request.FolderId, cancellationToken);

        if (folder is null || folder.IsDeleted)
            return Result.Failure<FolderDto>("Thư mục không tồn tại.");

        var drive = await driveAccessService.EnsureCanManageAsync(folder.DriveKind, folder.DriveOwnerId, cancellationToken);

        // Guard handover lock: source folder
        try { await lockGuard.EnsureNotLockedAsync(folder.Id, cancellationToken); }
        catch (BusinessRuleException ex) { return Result.Failure<FolderDto>(ex.Message); }

        // Validate destination
        if (request.TargetParentFolderId.HasValue)
        {
            var target = await db.Folders.AsNoTracking()
                .FirstOrDefaultAsync(f => f.Id == request.TargetParentFolderId.Value, cancellationToken);

            if (target is null || target.IsDeleted)
                return Result.Failure<FolderDto>("Thư mục đích không tồn tại hoặc đã bị xoá.");

            // Must be same drive
            if (target.DriveKind != folder.DriveKind || target.DriveOwnerId != folder.DriveOwnerId)
                return Result.Failure<FolderDto>("Không thể di chuyển thư mục sang Drive khác.");

            // Cannot move into itself or a descendant
            if (target.Id == folder.Id || await IsDescendantAsync(db, folder.Id, target.Id, cancellationToken))
                return Result.Failure<FolderDto>("Không thể di chuyển thư mục vào chính nó hoặc thư mục con của nó.");

            // Guard handover lock: destination folder
            try { await lockGuard.EnsureNotLockedAsync(request.TargetParentFolderId, cancellationToken); }
            catch (BusinessRuleException ex) { return Result.Failure<FolderDto>(ex.Message); }
        }

        // Capture old parent node before physical move (for rollback)
        var oldParentNode = folder.ParentFolderId.HasValue
            ? StorageNode.ForFolder(folder.ParentFolderId.Value)
            : null;

        // Handle name clash at destination - auto-rename
        var siblingsQuery = db.Folders.AsNoTracking()
            .Where(f => f.Id != folder.Id
                        && !f.IsDeleted
                        && f.DriveKind == folder.DriveKind
                        && f.DriveOwnerId == folder.DriveOwnerId
                        && f.TenantId == folder.TenantId);

        if (request.TargetParentFolderId.HasValue)
            siblingsQuery = siblingsQuery.Where(f => f.ParentFolderId == request.TargetParentFolderId);
        else
            siblingsQuery = siblingsQuery.Where(f => f.ParentFolderId == null);

        var siblingNames = await siblingsQuery.Select(f => f.Name).ToListAsync(cancellationToken);
        var newName = FolderNameRules.NextFreeName(folder.Name, siblingNames);

        // Physical move (provider ops first)
        var movedNode = StorageNode.ForFolder(folder.Id);
        var newParentNode = request.TargetParentFolderId.HasValue
            ? StorageNode.ForFolder(request.TargetParentFolderId.Value)
            : null;

        await physicalMoveService.MoveAsync(movedNode, newParentNode, drive, cancellationToken);

        // DB update — if this fails, revert the physical move
        folder.ParentFolderId = request.TargetParentFolderId;
        folder.Name = newName;
        folder.AuthorizationVersion = checked(folder.AuthorizationVersion + 1);

        var operationId = Guid.NewGuid();
        await BumpDescendantFilesAsync(db, folder.Id, folder.TenantId, operationId, cancellationToken);

        // Audit for interim management
        if (drive.Kind == DriveKind.DepartmentShared)
        {
            var actingRole = await departmentAuthority.EnsureCanActAsLeadAsync(drive.OwnerId, cancellationToken);
            departmentAuthority.AddInterimAuditIfNeeded(actingRole, drive.OwnerId, "MoveFolder", "Folder", folder.Id, $"Di chuyển thư mục '{folder.Name}'");
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception saveEx)
        {
            logger.LogWarning(saveEx, "SaveChanges failed for folder {FolderId} move; attempting physical revert.", folder.Id);
            try
            {
                await physicalMoveService.MoveAsync(movedNode, oldParentNode, drive, CancellationToken.None);
            }
            catch (Exception revertEx)
            {
                logger.LogError(revertEx,
                    "Physical move revert failed for folder {FolderId}. Manual reconciliation required.",
                    folder.Id);
                logger.LogError(saveEx,
                    "Original SaveChanges failure for folder {FolderId}.",
                    folder.Id);
            }
            throw;
        }

        return Result.Success(new FolderDto(
            folder.Id, folder.Name, folder.ParentFolderId,
            folder.DriveKind, folder.DriveOwnerId, folder.CreatedAt));
    }

    private static async Task<bool> IsDescendantAsync(
        IApplicationDbContext db, Guid ancestorId, Guid candidateId, CancellationToken ct)
    {
        var folders = await db.Folders.AsNoTracking()
            .Where(f => f.TenantId == db.Folders.Where(x => x.Id == ancestorId).Select(x => x.TenantId).FirstOrDefault())
            .Select(f => new { f.Id, f.ParentFolderId })
            .ToListAsync(ct);

        var lookup = folders.ToDictionary(f => f.Id, f => f.ParentFolderId);
        var current = candidateId;
        var seen = new HashSet<Guid>();
        while (true)
        {
            if (!seen.Add(current)) return false;
            if (!lookup.TryGetValue(current, out var parentId) || parentId is null) return false;
            if (parentId.Value == ancestorId) return true;
            current = parentId.Value;
        }
    }

    private static async Task BumpDescendantFilesAsync(
        IApplicationDbContext db, Guid rootFolderId, Guid tenantId, Guid operationId, CancellationToken ct)
    {
        var allFolders = await db.Folders.AsNoTracking()
            .Where(f => f.TenantId == tenantId)
            .Select(f => new { f.Id, f.ParentFolderId })
            .ToListAsync(ct);

        var affected = new HashSet<Guid> { rootFolderId };
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (var f in allFolders)
                if (f.ParentFolderId.HasValue && affected.Contains(f.ParentFolderId.Value))
                    changed |= affected.Add(f.Id);
        }

        var files = await db.FileEntries
            .Where(f => f.TenantId == tenantId && !f.IsDeleted && f.FolderId.HasValue && affected.Contains(f.FolderId.Value))
            .ToListAsync(ct);

        foreach (var file in files)
        {
            file.AuthorizationVersion = checked(file.AuthorizationVersion + 1);
            db.DocumentOutboxMessages.Add(new DocumentOutboxMessage
            {
                TenantId = tenantId,
                FileId = file.Id,
                DocumentVersion = file.DocumentVersion,
                EventType = "DocumentPermissionsChanged",
                IdempotencyKey = $"move-folder:{operationId:N}:{file.Id:N}",
                Payload = "{}"
            });
        }
    }
}
