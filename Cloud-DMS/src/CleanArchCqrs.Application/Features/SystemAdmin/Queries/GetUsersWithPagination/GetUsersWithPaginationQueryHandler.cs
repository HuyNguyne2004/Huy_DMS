using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.SystemAdmin.DTOs;
using MediatR;
using Microsoft.EntityFrameworkCore;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CleanArchCqrs.Application.Features.SystemAdmin.Queries.GetUsersWithPagination;

/// <summary>
/// Xử lý truy vấn danh sách người dùng phân trang dành riêng cho Quản trị viên toàn hệ thống (SystemAdmin).
/// Áp dụng mẫu thiết kế CQRS (Clean Architecture) với các tối ưu hóa truy vấn EF Core:
/// - AsNoTracking: Tắt theo dõi đối tượng để tiết kiệm bộ nhớ và tăng tốc độ đọc dữ liệu.
/// - AsSplitQuery: Tách nhỏ câu lệnh SQL khi nạp nhiều quan hệ (Includes) để tránh bùng nổ dữ liệu (Cartesian Explosion).
/// - Sargable Search: Tìm kiếm chuỗi qua EF.Functions.Like tối ưu chỉ mục (Index).
/// - Giới hạn kích thước trang (PageSize Limit): Ngăn chặn tấn công cạn kiệt tài nguyên (DoS).
/// </summary>
public class GetUsersWithPaginationQueryHandler 
    : IRequestHandler<GetUsersWithPaginationQuery, Result<PaginatedList<UserDto>>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;

    /// <summary>
    /// Khởi tạo Handler với DbContext và dịch vụ xác định thông tin phiên người dùng hiện tại.
    /// </summary>
    /// <param name="context">Giao diện kết nối CSDL trung tâm.</param>
    /// <param name="currentUserService">Dịch vụ cung cấp thông tin danh tính, vai trò và phạm vi của người gọi.</param>
    public GetUsersWithPaginationQueryHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService)
    {
        _context = context;
        _currentUserService = currentUserService;
    }

    /// <summary>
    /// Thực thi truy vấn danh sách người dùng với các bộ lọc nghiệp vụ và phân trang an toàn.
    /// </summary>
    /// <param name="request">Thông tin bộ lọc và tham số phân trang từ SystemAdmin.</param>
    /// <param name="cancellationToken">Token hủy tác vụ bất đồng bộ.</param>
    /// <returns>Danh sách người dùng phân trang kèm mã trạng thái kết quả Result.</returns>
    public async Task<Result<PaginatedList<UserDto>>> Handle(
        GetUsersWithPaginationQuery request, 
        CancellationToken cancellationToken)
    {
        // -----------------------------------------------------------------------------------------
        // 1. Kiểm soát phân quyền: Chỉ Quản trị viên hệ thống (SystemAdmin) mới được phép thực thi
        // -----------------------------------------------------------------------------------------
        var callerRole = _currentUserService.Role;
        if (callerRole != "SystemAdmin")
        {
            return Result<PaginatedList<UserDto>>.Failure("Chỉ Quản trị viên toàn hệ thống (SystemAdmin) mới có quyền truy vấn danh sách người dùng này.");
        }

        // -----------------------------------------------------------------------------------------
        // 2. Khởi tạo truy vấn cơ sở dữ liệu với các mối quan hệ cần thiết
        // - Nạp đầy đủ thông tin Doanh nghiệp (Tenant), Phòng ban (Department) và Vai trò (UserRoles/Role/Permissions)
        // -----------------------------------------------------------------------------------------
        var query = _context.Users
            .AsNoTracking()
            .AsSplitQuery()
            .Include(u => u.Tenant)
            .Include(u => u.Department)
            .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
                    .ThenInclude(r => r.RolePermissions)
                        .ThenInclude(rp => rp.Permission)
            .AsQueryable();

        // -----------------------------------------------------------------------------------------
        // 3. Áp dụng các bộ lọc nghiệp vụ theo yêu cầu từ SystemAdmin
        // -----------------------------------------------------------------------------------------

        // 3.1. Tìm kiếm theo từ khóa (áp dụng trên Họ, Tên, Email hoặc Số điện thoại)
        if (!string.IsNullOrWhiteSpace(request.SearchTerm))
        {
            var pattern = $"%{request.SearchTerm.Trim()}%";
            query = query.Where(u => 
                EF.Functions.Like(u.FirstName, pattern) || 
                EF.Functions.Like(u.LastName, pattern) || 
                EF.Functions.Like(u.Email, pattern) || 
                (u.PhoneNumber != null && EF.Functions.Like(u.PhoneNumber, pattern)));
        }

        // 3.2. Lọc theo vai trò người dùng (RoleId)
        if (request.RoleId.HasValue)
        {
            query = query.Where(u => u.UserRoles.Any(ur => ur.RoleId == request.RoleId.Value));
        }

        // 3.3. Lọc theo Doanh nghiệp / Tổ chức cụ thể (TenantId)
        if (request.TenantId.HasValue)
        {
            query = query.Where(u => u.TenantId == request.TenantId.Value);
        }

        // 3.4. Lọc theo Phòng ban cụ thể (DepartmentId)
        if (request.DepartmentId.HasValue)
        {
            query = query.Where(u => u.DepartmentId == request.DepartmentId.Value);
        }

        // 3.5. Lọc theo trạng thái tài khoản (Hoạt động / Tạm dừng)
        if (request.IsActive.HasValue)
        {
            query = query.Where(u => u.IsActive == request.IsActive.Value);
        }

        // -----------------------------------------------------------------------------------------
        // 4. Sắp xếp kết quả: Ưu tiên tài khoản mới tạo nhất lên đầu
        // -----------------------------------------------------------------------------------------
        query = query.OrderByDescending(u => u.CreatedAt);

        // -----------------------------------------------------------------------------------------
        // 5. Phân trang an toàn (Bảo vệ hệ thống chống tràn RAM / DoS)
        // - Chuẩn hóa số trang: Nếu <= 0 thì tự động đưa về trang 1
        // - Giới hạn kích thước trang (PageSize): Giới hạn trong khoảng từ 1 đến 100 bản ghi
        // -----------------------------------------------------------------------------------------
        var totalCount = await query.CountAsync(cancellationToken);
        var pageNumber = request.PageNumber <= 0 ? 1 : request.PageNumber;
        var pageSize = Math.Clamp(request.PageSize <= 0 ? 10 : request.PageSize, 1, 100);

        var users = await query
            .Skip((pageNumber - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        // -----------------------------------------------------------------------------------------
        // 6. Ánh xạ từ Thực thể CSDL (Entity) sang DTO tầng ứng dụng và trả về kết quả
        // -----------------------------------------------------------------------------------------
        var dtoList = users.Select(UserDto.FromEntity).ToList();

        var paginatedResult = new PaginatedList<UserDto>(dtoList, totalCount, pageNumber, pageSize);
        return Result<PaginatedList<UserDto>>.Success(paginatedResult);
    }
}
