using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.SetOwnDepartmentRetentionPolicy;

public class SetOwnDepartmentRetentionPolicyCommandHandler
    : IRequestHandler<SetOwnDepartmentRetentionPolicyCommand, Result<Guid>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;

    public SetOwnDepartmentRetentionPolicyCommandHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService)
    {
        _context = context;
        _currentUserService = currentUserService;
    }

    public async Task<Result<Guid>> Handle(
        SetOwnDepartmentRetentionPolicyCommand request,
        CancellationToken cancellationToken)
    {
        var userId = _currentUserService.UserId;
        var tenantId = _currentUserService.TenantId;

        if (!userId.HasValue || !tenantId.HasValue)
        {
            return Result<Guid>.Failure("Yêu cầu không hợp lệ: Chưa xác thực danh tính người dùng hoặc tổ chức.");
        }

        var departmentId = _currentUserService.DepartmentId;
        if (!departmentId.HasValue)
        {
            departmentId = await _context.Users
                .Where(u => u.Id == userId.Value && u.TenantId == tenantId.Value)
                .Select(u => u.DepartmentId)
                .FirstOrDefaultAsync(cancellationToken);
        }

        if (!departmentId.HasValue)
        {
            return Result<Guid>.Failure("Tài khoản của bạn chưa được gắn với phòng ban nào hoặc chưa thiết lập phòng ban.");
        }

        var department = await _context.Departments
            .FirstOrDefaultAsync(d => d.Id == departmentId.Value && d.TenantId == tenantId.Value, cancellationToken);

        if (department == null)
        {
            return Result<Guid>.Failure("Không tìm thấy thông tin phòng ban trong tổ chức của bạn.");
        }

        var oldDays = department.RetentionDays;
        department.RetentionDays = request.RetentionDays;

        var auditLog = new AuditLog
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId.Value,
            DepartmentId = department.Id,
            UserId = userId.Value,
            Action = "DepartmentRetentionPolicyUpdated",
            EntityName = "Department",
            EntityId = department.Id,
            Details = $"Trưởng phòng đã cập nhật thời hạn lưu trữ tệp tin phòng ban '{department.Name}' ({department.Code}) từ {oldDays} ngày thành {request.RetentionDays} ngày.",
            CreatedAt = DateTime.UtcNow
        };
        _context.AuditLogs.Add(auditLog);

        await _context.SaveChangesAsync(cancellationToken);

        return Result<Guid>.Success(department.Id);
    }
}

