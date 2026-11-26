using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Application.Features.Drive.DTOs;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Drive.Commands.RestoreFolder;

public sealed class RestoreFolderCommandHandler(
    IApplicationDbContext db,
    IDriveAccessService driveAccessService,
    IDepartmentAuthority departmentAuthority,
    IDriveTrashService trashService) : IRequestHandler<RestoreFolderCommand, Result<FolderDto>>
{
    public async Task<Result<FolderDto>> Handle(RestoreFolderCommand request, CancellationToken cancellationToken)
    {
        try
        {
            var folder = await db.Folders.AsNoTracking()
                .IgnoreQueryFilters()
                .FirstOrDefaultAsync(f => f.Id == request.FolderId, cancellationToken);

            if (folder is null)
                return Result.Failure<FolderDto>("Thư mục không tồn tại.");

            var drive = await driveAccessService.EnsureCanManageAsync(folder.DriveKind, folder.DriveOwnerId, cancellationToken);

            // Audit for interim management
            if (drive.Kind == DriveKind.DepartmentShared)
            {
                var actingRole = await departmentAuthority.EnsureCanActAsLeadAsync(drive.OwnerId, cancellationToken);
                departmentAuthority.AddInterimAuditIfNeeded(actingRole, drive.OwnerId, "RestoreFolder", "Folder", folder.Id, $"Khôi phục thư mục '{folder.Name}' từ thùng rác");
            }

            var restored = await trashService.RestoreFolderAsync(request.FolderId, cancellationToken);
            return Result.Success(new FolderDto(
                restored.Id, restored.Name, restored.ParentFolderId,
                restored.DriveKind, restored.DriveOwnerId, restored.CreatedAt));
        }
        catch (DriveAccessDeniedException)
        {
            throw;
        }
        catch (BusinessRuleException ex)
        {
            return Result.Failure<FolderDto>(ex.Message);
        }
        catch
        {
            return Result.Failure<FolderDto>("Đã xảy ra lỗi, vui lòng thử lại.");
        }
    }
}
