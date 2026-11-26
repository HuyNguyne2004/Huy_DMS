using CleanArchCqrs.Domain.Entities;

namespace CleanArchCqrs.Application.Features.Quota.Services;

/// <summary>
/// Xác định vai trò của một tài khoản cho luồng duyệt quota, đọc từ <see cref="User.UserRoles"/> đã load
/// (cần Include UserRoles.Role). Dùng dữ liệu DB thay vì role trong JWT vì requester KHÔNG phải người
/// đang đăng nhập khi duyệt.
/// </summary>
public static class QuotaAccountRoles
{
    public const string SystemAdmin = "SystemAdmin";
    public const string TenantAdmin = "TenantAdmin";
    public const string DepartmentAdmin = "DepartmentAdmin";
    public const string Employee = "Employee";

    /// <summary>
    /// Trả về vai trò cao nhất của tài khoản (SystemAdmin > TenantAdmin > DepartmentAdmin > Employee),
    /// hoặc null nếu không có vai trò nào đã biết.
    /// </summary>
    public static string? Resolve(User user)
    {
        var names = user.UserRoles
            .Select(ur => ur.Role?.Name)
            .Where(n => n != null)
            .ToHashSet(StringComparer.Ordinal);

        if (names.Contains(SystemAdmin)) return SystemAdmin;
        if (names.Contains(TenantAdmin)) return TenantAdmin;
        if (names.Contains(DepartmentAdmin)) return DepartmentAdmin;
        if (names.Contains(Employee)) return Employee;
        return null;
    }
}
