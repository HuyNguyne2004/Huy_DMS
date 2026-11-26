using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.DepartmentAdmin.Queries.GetDepartmentQuotaBreakdown;

public sealed record GetDepartmentQuotaBreakdownQuery(Guid DepartmentId)
    : IRequest<Result<DepartmentQuotaBreakdownDto>>;

public sealed record DepartmentQuotaBreakdownDto(
    long TotalBytes,
    long LeadBytes,
    long EmployeesBytes,
    long SharedBytes,
    long FreeBytes);

public class GetDepartmentQuotaBreakdownQueryHandler
    : IRequestHandler<GetDepartmentQuotaBreakdownQuery, Result<DepartmentQuotaBreakdownDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly IDepartmentAuthority _departmentAuthority;

    public GetDepartmentQuotaBreakdownQueryHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        IDepartmentAuthority departmentAuthority)
    {
        _context = context;
        _currentUserService = currentUserService;
        _departmentAuthority = departmentAuthority;
    }

    public async Task<Result<DepartmentQuotaBreakdownDto>> Handle(
        GetDepartmentQuotaBreakdownQuery request,
        CancellationToken cancellationToken)
    {
        var department = await _context.Departments
            .AsNoTracking()
            .FirstOrDefaultAsync(d => d.Id == request.DepartmentId, cancellationToken);

        if (department == null)
            return Result<DepartmentQuotaBreakdownDto>.Failure("Không tìm thấy thông tin Phòng ban.");

        // Kiểm tra quyền: DepartmentAdmin của đúng phòng ban, TenantAdmin khi phòng khuyết, hoặc SystemAdmin
        try
        {
            await _departmentAuthority.EnsureCanActAsLeadAsync(request.DepartmentId, cancellationToken);
        }
        catch (DriveAccessDeniedException ex)
        {
            return Result<DepartmentQuotaBreakdownDto>.Failure(ex.Message);
        }

        // TotalBytes = tổng GrantedBytes phần Department
        var totalBytes = await _context.QuotaAllocations
            .AsNoTracking()
            .Where(a => a.OwnerKind == QuotaOwnerKind.Department && a.OwnerId == request.DepartmentId)
            .SumAsync(a => a.GrantedBytes, cancellationToken);

        // SharedBytes = phần DepartmentShared
        var sharedBytes = await _context.QuotaAllocations
            .AsNoTracking()
            .Where(a => a.OwnerKind == QuotaOwnerKind.DepartmentShared && a.OwnerId == request.DepartmentId)
            .SumAsync(a => a.GrantedBytes, cancellationToken);

        // Lấy tất cả user active trong phòng cùng vai trò của họ
        var usersInDept = await (
            from u in _context.Users.AsNoTracking()
            where u.DepartmentId == request.DepartmentId && u.IsActive
            join ur in _context.UserRoles.AsNoTracking() on u.Id equals ur.UserId into urJoin
            from userRole in urJoin.DefaultIfEmpty()
            join r in _context.Roles.AsNoTracking() on userRole.RoleId equals r.Id into rJoin
            from role in rJoin.DefaultIfEmpty()
            select new { u.Id, RoleName = role != null ? role.Name : null }
        ).ToListAsync(cancellationToken);

        var leadUserIds = usersInDept
            .Where(u => u.RoleName == "DepartmentAdmin")
            .Select(u => u.Id)
            .Distinct()
            .ToHashSet();

        var employeeUserIds = usersInDept
            .Where(u => u.RoleName != "DepartmentAdmin")
            .Select(u => u.Id)
            .Distinct()
            .Where(id => !leadUserIds.Contains(id))
            .ToHashSet();

        // LeadBytes = tổng User quota của DepartmentAdmin trong phòng
        var leadBytes = 0L;
        if (leadUserIds.Count > 0)
        {
            leadBytes = await _context.QuotaAllocations
                .AsNoTracking()
                .Where(a => a.OwnerKind == QuotaOwnerKind.User && leadUserIds.Contains(a.OwnerId))
                .SumAsync(a => a.GrantedBytes, cancellationToken);
        }

        // EmployeesBytes = tổng User quota của các user còn lại trong phòng
        var employeesBytes = 0L;
        if (employeeUserIds.Count > 0)
        {
            employeesBytes = await _context.QuotaAllocations
                .AsNoTracking()
                .Where(a => a.OwnerKind == QuotaOwnerKind.User && employeeUserIds.Contains(a.OwnerId))
                .SumAsync(a => a.GrantedBytes, cancellationToken);
        }

        var freeBytes = Math.Max(0, totalBytes - leadBytes - employeesBytes - sharedBytes);

        return Result<DepartmentQuotaBreakdownDto>.Success(
            new DepartmentQuotaBreakdownDto(totalBytes, leadBytes, employeesBytes, sharedBytes, freeBytes));
    }
}
