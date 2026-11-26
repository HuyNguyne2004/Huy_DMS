using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.SystemAdmin.DTOs;
using MediatR;
using Microsoft.EntityFrameworkCore;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CleanArchCqrs.Application.Features.TenantAdmin.Queries.GetTenantUsers;

/// <summary>
/// Query lấy danh sách người dùng trong phạm vi Doanh nghiệp (Tenant),
/// dành riêng cho Tenant Admin hoặc System Admin theo dõi tổ chức.
/// </summary>
public record GetTenantUsersWithPaginationQuery : IRequest<Result<PaginatedList<UserDto>>>
{
    public Guid TenantId { get; init; }
    public string? SearchTerm { get; init; }
    public Guid? RoleId { get; init; }
    public Guid? DepartmentId { get; init; }
    public bool? IsActive { get; init; }
    public int PageNumber { get; init; } = 1;
    public int PageSize { get; init; } = 10;
}

public class GetTenantUsersWithPaginationQueryHandler
    : IRequestHandler<GetTenantUsersWithPaginationQuery, Result<PaginatedList<UserDto>>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;

    public GetTenantUsersWithPaginationQueryHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService)
    {
        _context = context;
        _currentUserService = currentUserService;
    }

    public async Task<Result<PaginatedList<UserDto>>> Handle(
        GetTenantUsersWithPaginationQuery request,
        CancellationToken cancellationToken)
    {
        if (request.TenantId == Guid.Empty)
        {
            return Result<PaginatedList<UserDto>>.Failure("Mã tổ chức (TenantId) không hợp lệ.");
        }

        // Kiểm tra phân quyền truy cập Tenant
        var callerRole = _currentUserService.Role;
        var callerTenantId = _currentUserService.TenantId;

        if (callerRole == "TenantAdmin")
        {
            if (!callerTenantId.HasValue && _currentUserService.UserId.HasValue)
            {
                var caller = await _context.Users
                    .AsNoTracking()
                    .FirstOrDefaultAsync(u => u.Id == _currentUserService.UserId.Value, cancellationToken);
                callerTenantId = caller?.TenantId;
            }

            if (!callerTenantId.HasValue || callerTenantId.Value != request.TenantId)
            {
                return Result<PaginatedList<UserDto>>.Failure("Bạn chỉ có quyền xem người dùng trong tổ chức của mình.");
            }
        }
        else if (callerRole == "DepartmentAdmin")
        {
            var callerDeptId = _currentUserService.DepartmentId;
            if (!callerTenantId.HasValue && _currentUserService.UserId.HasValue)
            {
                var caller = await _context.Users
                    .AsNoTracking()
                    .FirstOrDefaultAsync(u => u.Id == _currentUserService.UserId.Value, cancellationToken);
                callerTenantId = caller?.TenantId;
                callerDeptId = caller?.DepartmentId;
            }

            if (!callerTenantId.HasValue || callerTenantId.Value != request.TenantId)
            {
                return Result<PaginatedList<UserDto>>.Failure("Tổ chức không khớp với thông tin của bạn.");
            }
        }
        else if (callerRole != "SystemAdmin")
        {
            return Result<PaginatedList<UserDto>>.Failure("Bạn không có quyền truy cập danh sách người dùng của tổ chức này.");
        }

        // Xây dựng truy vấn người dùng thuộc Tenant
        var query = _context.Users
            .AsNoTracking()
            .AsSplitQuery()
            .Include(u => u.Tenant)
            .Include(u => u.Department)
            .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
                    .ThenInclude(r => r.RolePermissions)
                        .ThenInclude(rp => rp.Permission)
            .Where(u => u.TenantId == request.TenantId)
            .AsQueryable();

        // 1. Phân quyền cấp Trưởng phòng nếu caller là DepartmentAdmin
        if (callerRole == "DepartmentAdmin")
        {
            var callerDeptId = _currentUserService.DepartmentId;
            if (callerDeptId.HasValue)
            {
                query = query.Where(u => u.DepartmentId == callerDeptId.Value);
            }
        }
        else if (request.DepartmentId.HasValue)
        {
            query = query.Where(u => u.DepartmentId == request.DepartmentId.Value);
        }

        // 2. Tìm kiếm (Họ tên, Email, Số điện thoại)
        if (!string.IsNullOrWhiteSpace(request.SearchTerm))
        {
            var pattern = $"%{request.SearchTerm.Trim()}%";
            query = query.Where(u =>
                EF.Functions.Like(u.FirstName, pattern) ||
                EF.Functions.Like(u.LastName, pattern) ||
                EF.Functions.Like(u.Email, pattern) ||
                (u.PhoneNumber != null && EF.Functions.Like(u.PhoneNumber, pattern)));
        }

        // 3. Lọc theo vai trò (RoleId)
        if (request.RoleId.HasValue)
        {
            query = query.Where(u => u.UserRoles.Any(ur => ur.RoleId == request.RoleId.Value));
        }

        // 4. Lọc theo trạng thái
        if (request.IsActive.HasValue)
        {
            query = query.Where(u => u.IsActive == request.IsActive.Value);
        }

        // 5. Sắp xếp theo ngày tạo mới nhất
        query = query.OrderByDescending(u => u.CreatedAt);

        // 6. Phân trang
        var totalCount = await query.CountAsync(cancellationToken);
        var pageNumber = request.PageNumber <= 0 ? 1 : request.PageNumber;
        var pageSize = Math.Clamp(request.PageSize <= 0 ? 10 : request.PageSize, 1, 100);

        var users = await query
            .Skip((pageNumber - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        var dtoList = users.Select(UserDto.FromEntity).ToList();

        var paginatedResult = new PaginatedList<UserDto>(dtoList, totalCount, pageNumber, pageSize);
        return Result<PaginatedList<UserDto>>.Success(paginatedResult);
    }
}
