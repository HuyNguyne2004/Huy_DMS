using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Drive.DTOs;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Enums;
using MediatR;

namespace CleanArchCqrs.Application.Features.Drive.Queries.GetDriveChildren;

public sealed class GetDriveChildrenQueryHandler(
    IDriveAccessService driveAccessService,
    DriveChildrenReader reader) : IRequestHandler<GetDriveChildrenQuery, Result<DriveChildrenDto>>
{
    public async Task<Result<DriveChildrenDto>> Handle(GetDriveChildrenQuery request, CancellationToken cancellationToken)
    {
        var drive = await driveAccessService.ResolveForReadAsync(request.Drive, request.DepartmentId, cancellationToken);

        // Determine whether the caller has only read access (Employee viewing DepartmentShared)
        var isReadOnlyDrive = false;
        if (drive.Kind == DriveKind.DepartmentShared)
        {
            try { await driveAccessService.EnsureCanManageAsync(drive.Kind, drive.OwnerId, cancellationToken); }
            catch (DriveAccessDeniedException) { isReadOnlyDrive = true; }
        }

        var result = await reader.ReadAsync(drive, request.FolderId, cancellationToken);
        if (!result.IsSuccess)
            return result;

        var dto = result.Value!;
        if (isReadOnlyDrive && !dto.IsReadOnly)
            return Result.Success(dto with { IsReadOnly = true });

        return result;
    }
}
