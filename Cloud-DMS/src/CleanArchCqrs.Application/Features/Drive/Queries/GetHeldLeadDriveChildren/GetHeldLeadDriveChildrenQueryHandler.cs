using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Application.Features.Drive.DTOs;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Drive.Queries.GetHeldLeadDriveChildren;

public sealed class GetHeldLeadDriveChildrenQueryHandler(
    IApplicationDbContext db,
    IDepartmentAuthority departmentAuthority,
    ICurrentUserService currentUserService,
    DriveChildrenReader reader) : IRequestHandler<GetHeldLeadDriveChildrenQuery, Result<DriveChildrenDto>>
{
    public async Task<Result<DriveChildrenDto>> Handle(GetHeldLeadDriveChildrenQuery request, CancellationToken cancellationToken)
    {
        // Throws DriveAccessDeniedException(NotVacant) if caller is not Lead or InterimTenantAdmin
        await departmentAuthority.EnsureCanActAsLeadAsync(request.DepartmentId, cancellationToken);

        var department = await db.Departments.AsNoTracking()
            .FirstOrDefaultAsync(d => d.Id == request.DepartmentId, cancellationToken);

        if (department is null)
            return Result.Failure<DriveChildrenDto>("Phòng ban không tồn tại.");

        // No vacant lead — return empty list
        if (!department.VacantLeadUserId.HasValue)
            return Result.Success(new DriveChildrenDto(
                Array.Empty<FolderDto>(),
                Array.Empty<DriveFileDto>(),
                Array.Empty<BreadcrumbItemDto>())
            { IsReadOnly = true });

        var vacantLeadId = department.VacantLeadUserId.Value;

        // Get tenant ID from the caller's user record for the DriveRef
        var callerId = currentUserService.UserId ?? Guid.Empty;
        var callerTenantId = await db.Users.AsNoTracking()
            .Where(u => u.Id == callerId)
            .Select(u => (Guid?)u.TenantId)
            .FirstOrDefaultAsync(cancellationToken)
            ?? Guid.Empty;

        var drive = new DriveRef(DriveKind.Personal, vacantLeadId, callerTenantId, request.DepartmentId);

        var result = await reader.ReadAsync(drive, request.FolderId, cancellationToken);
        if (!result.IsSuccess)
            return result;

        // Result is always read-only
        return Result.Success(result.Value! with { IsReadOnly = true });
    }
}
