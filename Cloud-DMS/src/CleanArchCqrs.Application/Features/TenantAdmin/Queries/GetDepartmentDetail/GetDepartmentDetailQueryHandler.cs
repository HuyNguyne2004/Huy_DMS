using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.TenantAdmin.Queries.GetDepartmentDetail;

public class GetDepartmentDetailQueryHandler : IRequestHandler<GetDepartmentDetailQuery, Result<DepartmentDetailDto>>
{
    private readonly IApplicationDbContext _context;

    public GetDepartmentDetailQueryHandler(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<Result<DepartmentDetailDto>> Handle(
        GetDepartmentDetailQuery query,
        CancellationToken cancellationToken)
    {
        var department = await _context.Departments
            .AsNoTracking()
            .AsSplitQuery()
            .Include(d => d.Users)
                .ThenInclude(u => u.UserRoles)
                    .ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(d => d.Id == query.DepartmentId, cancellationToken);

        if (department == null || department.TenantId != query.TenantId)
            return Result<DepartmentDetailDto>.Failure("Not found");

        // UsedBytes from QuotaAllocations
        var usedBytes = await _context.QuotaAllocations
            .AsNoTracking()
            .Where(qa => qa.OwnerKind == QuotaOwnerKind.Department && qa.OwnerId == department.Id)
            .SumAsync(qa => qa.AllocatedToChildrenBytes, cancellationToken);

        // Lead: User with DepartmentAdmin role in this dept (active or invited/inactive)
        var leadUser = department.Users
            .Where(u => u.DepartmentId == department.Id &&
                        u.UserRoles.Any(ur => ur.Role != null && ur.Role.Name == "DepartmentAdmin"))
            .OrderByDescending(u => u.IsActive)
            .FirstOrDefault();

        // IsVacant: no active DepartmentAdmin
        bool isVacant = !department.Users.Any(u =>
            u.IsActive &&
            u.DepartmentId == department.Id &&
            u.UserRoles.Any(ur => ur.Role != null && ur.Role.Name == "DepartmentAdmin"));

        // Employees: active users with Employee role
        var employees = department.Users
            .Where(u => u.IsActive &&
                        u.DepartmentId == department.Id &&
                        u.UserRoles.Any(ur => ur.Role != null && ur.Role.Name == "Employee"))
            .Select(u => new DepartmentMemberDto(u.Id, u.FullName, u.Email, u.PhoneNumber, u.IsActive))
            .ToList();

        var leadDto = leadUser != null
            ? new DepartmentMemberDto(leadUser.Id, leadUser.FullName, leadUser.Email, leadUser.PhoneNumber, leadUser.IsActive)
            : null;

        var dto = new DepartmentDetailDto(
            Id: department.Id,
            Name: department.Name,
            Code: department.Code,
            Description: department.Description,
            QuotaBytes: department.QuotaBytes,
            UsedBytes: usedBytes,
            IsVacant: isVacant,
            Lead: leadDto,
            Employees: employees,
            HasHeldLeadFiles: department.VacantLeadUserId != null);

        return Result<DepartmentDetailDto>.Success(dto);
    }
}
