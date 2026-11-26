using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Common.Services;

public class QuotaBudgetService : IQuotaBudgetService
{
    private readonly IApplicationDbContext _context;

    public QuotaBudgetService(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<QuotaValidationResult> CanAllocateDepartmentQuotaAsync(
        Tenant tenant,
        long requestedQuotaBytes,
        Guid? excludingDepartmentId,
        CancellationToken cancellationToken)
    {
        var currentAllocated = await _context.Departments
            .Where(d => d.TenantId == tenant.Id && d.IsActive && (!excludingDepartmentId.HasValue || d.Id != excludingDepartmentId.Value))
            .SumAsync(d => (long)d.QuotaBytes, cancellationToken);

        var remaining = tenant.StorageQuotaBytes - currentAllocated;
        if (requestedQuotaBytes > remaining)
        {
            return QuotaValidationResult.Failure(
                $"Yêu cầu cấp {requestedQuotaBytes} bytes vượt quá hạn mức khả dụng của Tổ chức (còn lại {remaining} bytes).",
                remaining);
        }

        return QuotaValidationResult.Success(remaining - requestedQuotaBytes);
    }

    public async Task<QuotaValidationResult> CanAllocateUserQuotaAsync(
        Department department,
        long requestedQuotaBytes,
        Guid? excludingUserId,
        CancellationToken cancellationToken)
    {
        var currentAllocated = await _context.UserStorageQuotas
            .Where(u => u.DepartmentId == department.Id && (!excludingUserId.HasValue || u.UserId != excludingUserId.Value))
            .SumAsync(u => (long)u.QuotaBytes, cancellationToken);

        var remaining = department.QuotaBytes - currentAllocated;
        if (requestedQuotaBytes > remaining)
        {
            return QuotaValidationResult.Failure(
                $"Yêu cầu cấp {requestedQuotaBytes} bytes vượt quá hạn mức khả dụng của Phòng ban (còn lại {remaining} bytes).",
                remaining);
        }

        return QuotaValidationResult.Success(remaining - requestedQuotaBytes);
    }
}
