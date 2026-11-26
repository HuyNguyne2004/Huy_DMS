using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.DepartmentAdmin.DTOs;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.DepartmentAdmin.Queries.GetDepartmentSetupInfo;

public class GetDepartmentSetupInfoQueryHandler : IRequestHandler<GetDepartmentSetupInfoQuery, Result<DepartmentSetupInfoDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;

    public GetDepartmentSetupInfoQueryHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService)
    {
        _context = context;
        _currentUserService = currentUserService;
    }

    public async Task<Result<DepartmentSetupInfoDto>> Handle(
        GetDepartmentSetupInfoQuery request,
        CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var ct = deadline.Token;

        var userId = _currentUserService.UserId;
        var tenantId = _currentUserService.TenantId;

        if (!userId.HasValue || !tenantId.HasValue)
        {
            return Result<DepartmentSetupInfoDto>.Failure("Yêu cầu không hợp lệ: Chưa xác thực danh tính người dùng hoặc tổ chức.");
        }

        // Tải thông tin người dùng kèm Tenant, Department, Roles (AsNoTracking)
        var user = await _context.Users
            .AsNoTracking()
            .Include(u => u.Tenant)
            .Include(u => u.Department)
            .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(u => u.Id == userId.Value, ct);

        if (user == null)
        {
            return Result<DepartmentSetupInfoDto>.Failure("Không tìm thấy thông tin người dùng.");
        }

        var isDeptAdmin = user.UserRoles.Any(ur => ur.Role != null && ur.Role.Name == "DepartmentAdmin");
        if (!isDeptAdmin)
        {
            return Result<DepartmentSetupInfoDto>.Failure("Chỉ tài khoản Trưởng phòng (Department Admin) mới có quyền truy cập thông tin này.");
        }

        var tenantName = user.Tenant?.Name ?? "Tổ chức";

        // Trường hợp 1: Tài khoản đã hoàn tất thiết lập phòng ban trước đó (Đã có sẵn thông tin từ query trên)
        if (user.DepartmentId.HasValue)
        {
            long deptQuotaBytes = user.Department?.QuotaBytes ?? 0;
            double deptQuotaGB = Math.Round((double)deptQuotaBytes / (1024 * 1024 * 1024), 2);

            var alreadySetupDto = new DepartmentSetupInfoDto
            {
                AssignedQuotaBytes = deptQuotaBytes,
                AssignedQuotaGB = deptQuotaGB,
                AdminName = user.FullName,
                TenantName = tenantName,
                HasDepartment = true,
                DepartmentId = user.DepartmentId
            };

            return Result<DepartmentSetupInfoDto>.Success(alreadySetupDto);
        }

        // Trường hợp 2: Tài khoản chưa thiết lập phòng ban, lấy Quota ví tạm do TenantAdmin phân bổ
        var assignedQuotaBytes = await _context.UserStorageQuotas
            .AsNoTracking()
            .Where(q => q.UserId == user.Id)
            .Select(q => (long?)q.QuotaBytes)
            .FirstOrDefaultAsync(ct);

        if (!assignedQuotaBytes.HasValue || assignedQuotaBytes.Value <= 0)
        {
            return Result<DepartmentSetupInfoDto>.Failure(
                "Tài khoản của bạn chưa được cấp hạn mức lưu trữ (Quota). Vui lòng liên hệ Quản trị viên.");
        }

        double assignedQuotaGB = Math.Round((double)assignedQuotaBytes.Value / (1024 * 1024 * 1024), 2);

        var dto = new DepartmentSetupInfoDto
        {
            AssignedQuotaBytes = assignedQuotaBytes.Value,
            AssignedQuotaGB = assignedQuotaGB,
            AdminName = user.FullName,
            TenantName = tenantName,
            HasDepartment = false,
            DepartmentId = null
        };

        return Result<DepartmentSetupInfoDto>.Success(dto);
    }
}
