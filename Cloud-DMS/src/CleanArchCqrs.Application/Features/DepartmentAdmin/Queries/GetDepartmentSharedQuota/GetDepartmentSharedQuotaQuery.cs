using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.DepartmentAdmin.DTOs;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.DepartmentAdmin.Queries.GetDepartmentSharedQuota;

public record GetDepartmentSharedQuotaQuery(Guid DepartmentId) : IRequest<Result<DepartmentSharedQuotaDto>>;

public class GetDepartmentSharedQuotaQueryHandler
    : IRequestHandler<GetDepartmentSharedQuotaQuery, Result<DepartmentSharedQuotaDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly IQuotaPlacementService _quotaPlacementService;

    public GetDepartmentSharedQuotaQueryHandler(IApplicationDbContext context, IQuotaPlacementService quotaPlacementService)
    {
        _context = context;
        _quotaPlacementService = quotaPlacementService;
    }

    public async Task<Result<DepartmentSharedQuotaDto>> Handle(
        GetDepartmentSharedQuotaQuery request,
        CancellationToken cancellationToken)
    {
        var department = await _context.Departments
            .AsNoTracking()
            .FirstOrDefaultAsync(d => d.Id == request.DepartmentId, cancellationToken);

        if (department == null)
            return Result<DepartmentSharedQuotaDto>.Failure("Không tìm thấy thông tin Phòng ban.");

        var driveRef = new DriveRef(DriveKind.DepartmentShared, department.Id, department.TenantId, department.Id);
        var isUploadLocked = await _quotaPlacementService.IsUploadLockedAsync(driveRef, cancellationToken);
        var uploadableBytes = await _quotaPlacementService.GetUploadableBytesAsync(driveRef, cancellationToken);

        return Result<DepartmentSharedQuotaDto>.Success(new DepartmentSharedQuotaDto
        {
            DepartmentId = department.Id,
            DepartmentName = department.Name,
            SharedQuotaBytes = department.SharedQuotaBytes,
            SharedUsedBytes = department.SharedUsedBytes,
            IsUploadLocked = isUploadLocked,
            UploadableBytes = uploadableBytes
        });
    }
}
