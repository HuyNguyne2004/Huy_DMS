using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Drive.Commands.TrashFolder;

public sealed class TrashFolderCommandHandler(
    IApplicationDbContext db,
    IDriveAccessService driveAccessService,
    IDepartmentAuthority departmentAuthority,
    IDriveTrashService trashService,
    ICurrentUserService currentUserService,
    IHandoverLockGuard lockGuard,
    IDepartmentSharedLinkCleaner linkCleaner) : IRequestHandler<TrashFolderCommand, Result>
{
    public async Task<Result> Handle(TrashFolderCommand request, CancellationToken cancellationToken)
    {
        try
        {
            var folder = await db.Folders.AsNoTracking()
                .IgnoreQueryFilters()
                .FirstOrDefaultAsync(f => f.Id == request.FolderId, cancellationToken);

            if (folder is null)
                return Result.Failure("Thư mục không tồn tại.");

            var drive = await driveAccessService.EnsureCanManageAsync(folder.DriveKind, folder.DriveOwnerId, cancellationToken);
            await lockGuard.EnsureNotLockedAsync(folder.Id, cancellationToken);

            var actorUserId = currentUserService.UserId
                ?? throw new BusinessRuleException("Không xác định được người dùng.");

            // Audit for interim management
            if (drive.Kind == DriveKind.DepartmentShared)
            {
                var actingRole = await departmentAuthority.EnsureCanActAsLeadAsync(drive.OwnerId, cancellationToken);
                departmentAuthority.AddInterimAuditIfNeeded(actingRole, drive.OwnerId, "TrashFolder", "Folder", folder.Id, $"Chuyển thư mục '{folder.Name}' vào thùng rác");
            }

            // Remove department shared links before trashing
            if (drive.Kind == DriveKind.Personal)
            {
                // Collect all folder IDs in subtree
                var allFolders = await db.Folders.IgnoreQueryFilters()
                    .Select(f => new { f.Id, f.ParentFolderId })
                    .ToListAsync(cancellationToken);
                var subtree = new HashSet<Guid> { request.FolderId };
                var queue = new Queue<Guid>();
                queue.Enqueue(request.FolderId);
                while (queue.Count > 0)
                {
                    var cur = queue.Dequeue();
                    foreach (var child in allFolders.Where(f => f.ParentFolderId == cur))
                        if (subtree.Add(child.Id)) queue.Enqueue(child.Id);
                }
                var fileIds = await db.FileEntries.IgnoreQueryFilters()
                    .Where(f => f.FolderId.HasValue && subtree.Contains(f.FolderId!.Value))
                    .Select(f => f.Id)
                    .ToListAsync(cancellationToken);
                if (fileIds.Count > 0)
                    await linkCleaner.RemoveForFilesAsync(fileIds, cancellationToken);
            }
            else if (drive.Kind == DriveKind.DepartmentShared)
            {
                await linkCleaner.RemoveForSharedFolderTreeAsync(request.FolderId, cancellationToken);
            }

            await trashService.TrashFolderAsync(request.FolderId, actorUserId, cancellationToken);
            return Result.Success();
        }
        catch (DriveAccessDeniedException)
        {
            throw; // Let middleware handle as 403
        }
        catch (BusinessRuleException ex)
        {
            return Result.Failure(ex.Message);
        }
        catch
        {
            return Result.Failure("Đã xảy ra lỗi, vui lòng thử lại.");
        }
    }
}
