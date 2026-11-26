using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.TenantAdmin.DTOs;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.TenantAdmin.Queries.GetDepartments;

public class GetDepartmentsQueryHandler : IRequestHandler<GetDepartmentsQuery, Result<List<DepartmentDto>>>
{
    private readonly IApplicationDbContext _context;

    public GetDepartmentsQueryHandler(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<Result<List<DepartmentDto>>> Handle(
        GetDepartmentsQuery request,
        CancellationToken cancellationToken)
    {
        var departments = await _context.Departments
            .AsNoTracking()
            .AsSplitQuery()
            .Where(d => d.TenantId == request.TenantId)
            .Include(d => d.Users)
                .ThenInclude(u => u.UserRoles)
                    .ThenInclude(ur => ur.Role)
            .OrderBy(d => d.Name)
            .ToListAsync(cancellationToken);

        var deptIds = departments.Select(d => d.Id).ToList();

        // Compute StorageUsedBytes from QuotaAllocations (OwnerKind == Department)
        var allocations = await _context.QuotaAllocations
            .AsNoTracking()
            .Where(qa => qa.OwnerKind == QuotaOwnerKind.Department && deptIds.Contains(qa.OwnerId))
            .GroupBy(qa => qa.OwnerId)
            .Select(g => new { DeptId = g.Key, AllocatedBytes = g.Sum(x => x.AllocatedToChildrenBytes) })
            .ToListAsync(cancellationToken);

        var allocationMap = allocations.ToDictionary(a => a.DeptId, a => a.AllocatedBytes);

        // Vacant lead quota lookup: calculate quota for vacant departments where VacantLeadQuotaBytes is null
        var vacantLeadUserIds = departments
            .Where(d => d.VacantLeadUserId.HasValue)
            .Select(d => d.VacantLeadUserId!.Value)
            .Distinct()
            .ToList();

        Dictionary<Guid, long> vacantLeadQuotaMap = new();
        if (vacantLeadUserIds.Count > 0)
        {
            vacantLeadQuotaMap = await _context.QuotaAllocations
                .AsNoTracking()
                .Where(qa => qa.OwnerKind == QuotaOwnerKind.User && vacantLeadUserIds.Contains(qa.OwnerId))
                .GroupBy(qa => qa.OwnerId)
                .Select(g => new { UserId = g.Key, TotalBytes = g.Sum(x => x.GrantedBytes) })
                .ToDictionaryAsync(x => x.UserId, x => x.TotalBytes, cancellationToken);
        }

        var dtos = departments.Select(dept =>
        {
            var dto = DepartmentDto.FromEntity(dept);
            // Override StorageUsedBytes with allocation sum
            dto.StorageUsedBytes = allocationMap.TryGetValue(dept.Id, out var allocated) ? allocated : 0;

            // Fallback for VacantLeadQuotaBytes if not persisted
            if (dept.VacantLeadUserId.HasValue && (!dto.VacantLeadQuotaBytes.HasValue || dto.VacantLeadQuotaBytes.Value == 0))
            {
                if (vacantLeadQuotaMap.TryGetValue(dept.VacantLeadUserId.Value, out var vQuota) && vQuota > 0)
                {
                    dto.VacantLeadQuotaBytes = vQuota;
                }
            }
            // IsVacant: no active user with DepartmentAdmin role in this dept
            dto.IsVacant = !dept.Users.Any(u =>
                u.IsActive &&
                u.DepartmentId == dept.Id &&
                u.UserRoles.Any(ur => ur.Role != null && ur.Role.Name == "DepartmentAdmin"));
            return dto;
        }).ToList();

        return Result<List<DepartmentDto>>.Success(dtos);
    }
}
