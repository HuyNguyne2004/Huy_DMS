using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.SystemAdmin.DTOs;
using MediatR;
using System;

namespace CleanArchCqrs.Application.Features.SystemAdmin.Queries.GetUsersWithPagination;

/// <summary>
/// Truy vấn danh sách người dùng có phân trang và bộ lọc linh hoạt.
/// DÀNH RIÊNG CHO: Quản trị viên toàn hệ thống (SystemAdmin) theo dõi, kiểm toán và quản lý toàn bộ tài khoản trong hệ thống.
/// </summary>
public record GetUsersWithPaginationQuery : IRequest<Result<PaginatedList<UserDto>>>
{
    /// <summary>
    /// Từ khóa tìm kiếm (hỗ trợ tìm kiếm theo Họ, Tên, Email hoặc Số điện thoại).
    /// </summary>
    public string? SearchTerm { get; init; }

    /// <summary>
    /// Lọc người dùng theo ID của Vai trò (Role). Ví dụ: SystemAdmin, TenantAdmin, DepartmentAdmin, Employee,...
    /// </summary>
    public Guid? RoleId { get; init; }

    /// <summary>
    /// Lọc người dùng theo ID của Doanh nghiệp / Tổ chức (Tenant).
    /// </summary>
    public Guid? TenantId { get; init; }

    /// <summary>
    /// Lọc người dùng theo ID của Phòng ban (Department).
    /// </summary>
    public Guid? DepartmentId { get; init; }

    /// <summary>
    /// Lọc người dùng theo trạng thái hoạt động (true: Đang hoạt động, false: Tạm dừng / Vô hiệu hóa).
    /// </summary>
    public bool? IsActive { get; init; }

    /// <summary>
    /// Số thứ tự trang hiện tại (mặc định là trang 1).
    /// </summary>
    public int PageNumber { get; init; } = 1;

    /// <summary>
    /// Số lượng bản ghi trên một trang (mặc định là 10, tối đa 100).
    /// </summary>
    public int PageSize { get; init; } = 10;
}
