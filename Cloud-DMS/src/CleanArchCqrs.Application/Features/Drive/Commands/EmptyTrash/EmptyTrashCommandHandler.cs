using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Drive.Commands.EmptyTrash;

public sealed class EmptyTrashCommandHandler(
    IApplicationDbContext db,
    IDriveAccessService driveAccessService,
    IDriveTrashService trashService) : IRequestHandler<EmptyTrashCommand, Result>
{
    public async Task<Result> Handle(EmptyTrashCommand request, CancellationToken cancellationToken)
    {
        try
        {
            var drive = await driveAccessService.ResolveAsync(request.Drive, request.DepartmentId, cancellationToken);

            // Purge all top-level trashed folders
            var topFolders = await db.Folders.IgnoreQueryFilters()
                .Where(f => f.DriveKind == drive.Kind && f.DriveOwnerId == drive.OwnerId
                            && f.TenantId == drive.TenantId
                            && f.IsDeleted && f.TrashedWithFolderId == null)
                .Select(f => f.Id)
                .ToListAsync(cancellationToken);

            foreach (var fid in topFolders)
                await trashService.PurgeFolderAsync(fid, cancellationToken);

            // Purge all top-level binned files
            var topFiles = await db.FileEntries.IgnoreQueryFilters()
                .Where(f => f.DriveKind == drive.Kind && f.DriveOwnerId == drive.OwnerId
                            && f.TenantId == drive.TenantId
                            && f.Lifecycle == FileLifecycle.Binned && f.TrashedWithFolderId == null)
                .Select(f => f.Id)
                .ToListAsync(cancellationToken);

            foreach (var fid in topFiles)
                await trashService.PurgeFileAsync(fid, cancellationToken);

            return Result.Success();
        }
        catch (DriveAccessDeniedException)
        {
            throw;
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
