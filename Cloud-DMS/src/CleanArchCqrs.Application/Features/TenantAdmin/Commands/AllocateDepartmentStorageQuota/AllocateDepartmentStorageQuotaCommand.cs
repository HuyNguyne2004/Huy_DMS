using System.Data;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using static CleanArchCqrs.Application.Common.Utils.ByteFormatter;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.Quota.Locking;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Application.Features.TenantAdmin.DTOs;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.TenantAdmin.Commands.AllocateDepartmentStorageQuota;

public record AllocateDepartmentStorageQuotaCommand(
    Guid TenantId,
    Guid DepartmentId,
    long QuotaBytes
) : IRequest<Result<DepartmentStorageQuotaDto>>;

public class AllocateDepartmentStorageQuotaCommandHandler : IRequestHandler<AllocateDepartmentStorageQuotaCommand, Result<DepartmentStorageQuotaDto>>
{
    public const string OutOfScopeMessage = "Bạn không có quyền điều chỉnh hạn mức phòng ban của tổ chức này.";

    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly IQuotaAllocationService _quotaAllocationService;
    private readonly IQuotaLockMonitor _lockMonitor;
    private readonly IAccountFolderProvisioningService? _folderProvisioning;

    public AllocateDepartmentStorageQuotaCommandHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        IQuotaAllocationService quotaAllocationService,
        IQuotaLockMonitor lockMonitor,
        IAccountFolderProvisioningService? folderProvisioning = null)
    {
        _context = context;
        _currentUserService = currentUserService;
        _quotaAllocationService = quotaAllocationService;
        _lockMonitor = lockMonitor;
        _folderProvisioning = folderProvisioning;
    }

    public async Task<Result<DepartmentStorageQuotaDto>> Handle(
        AllocateDepartmentStorageQuotaCommand request,
        CancellationToken cancellationToken)
    {
        if (request.QuotaBytes < 0)
        {
            return Result<DepartmentStorageQuotaDto>.Failure("Hạn mức dung lượng không được là số âm.");
        }

        // Final review C-1 (IDOR): policy "storage.manage" cũng cấp cho TenantAdmin/DepartmentAdmin của MỌI
        // tenant, nên phải kiểm phạm vi người gọi tại đây. Chỉ SystemAdmin, hoặc TenantAdmin của CHÍNH tenant
        // chứa phòng ban. DepartmentAdmin không được tự nâng quota phòng ban (phải đi luồng yêu cầu/duyệt).
        // Tenant của caller lấy từ phiên xác thực (fallback DB), không tin tenantId trên route; phòng ban
        // được load bằng điều kiện TenantId == tenant của caller nên phòng ban tenant khác trả cùng thông báo
        // "không tìm thấy" như phòng ban không tồn tại (không rò thông tin).
        var isSystemAdmin = _currentUserService.Role == "SystemAdmin";
        if (!isSystemAdmin)
        {
            if (_currentUserService.Role != "TenantAdmin")
            {
                return Result<DepartmentStorageQuotaDto>.Failure(OutOfScopeMessage);
            }

            var callerTenantId = _currentUserService.TenantId;
            if (!callerTenantId.HasValue && _currentUserService.UserId.HasValue)
            {
                callerTenantId = await _context.Users
                    .Where(u => u.Id == _currentUserService.UserId.Value)
                    .Select(u => u.TenantId)
                    .FirstOrDefaultAsync(cancellationToken);
            }

            if (!callerTenantId.HasValue || callerTenantId.Value != request.TenantId)
            {
                return Result<DepartmentStorageQuotaDto>.Failure(OutOfScopeMessage);
            }
        }

        var strategy = _context.Database.CreateExecutionStrategy();

        var result = await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await _context.Database.BeginTransactionAsync(
                IsolationLevel.Serializable, cancellationToken);

            try
            {
                var tenant = await _context.Tenants
                    .FirstOrDefaultAsync(t => t.Id == request.TenantId, cancellationToken);

                if (tenant == null)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return Result<DepartmentStorageQuotaDto>.Failure("Không tìm thấy thông tin Tổ chức (Tenant).");
                }

                var department = await _context.Departments
                    .FirstOrDefaultAsync(d => d.Id == request.DepartmentId && d.TenantId == request.TenantId, cancellationToken);

                if (department == null)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return Result<DepartmentStorageQuotaDto>.Failure("Không tìm thấy Phòng ban tương ứng trong tổ chức.");
                }

                long oldQuota = department.StorageQuotaBytes;

                await _quotaAllocationService.SetTotalAsync(
                    QuotaOwnerKind.Department,
                    department.Id,
                    request.QuotaBytes,
                    cancellationToken);

                var totalAllocatedToUsers = await _context.UserStorageQuotas
                    .Where(q => q.User.DepartmentId == department.Id)
                    .SumAsync(q => q.QuotaBytes, cancellationToken);

                // Ghi AuditLog
                var auditLog = new AuditLog
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenant.Id,
                    UserId = _currentUserService.UserId,
                    Action = "AllocateDepartmentQuota",
                    EntityName = "Department",
                    EntityId = department.Id,
                    DepartmentId = department.Id,
                    Details = $"Cập nhật hạn mức lưu trữ phòng ban '{department.Name}' từ {FormatBytes(oldQuota)} thành {FormatBytes(request.QuotaBytes)}.",
                    CreatedAt = DateTime.UtcNow
                };
                _context.AuditLogs.Add(auditLog);

                await _context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                // Task 11: kiểm tra khoá/mở khoá sau khi điều chỉnh quota phòng ban
                await _lockMonitor.ReevaluateAsync(new LockReevaluation(
                    request.TenantId,
                    request.DepartmentId,
                    new[] { new QuotaOwnerRef(QuotaOwnerKind.Department, request.DepartmentId) },
                    true), cancellationToken);

                var dto = new DepartmentStorageQuotaDto
                {
                    DepartmentId = department.Id,
                    TenantId = department.TenantId,
                    DepartmentName = department.Name,
                    DepartmentCode = department.Code,
                    StorageQuotaBytes = department.StorageQuotaBytes,
                    StorageUsedBytes = department.StorageUsedBytes,
                    TotalAllocatedToUsersBytes = totalAllocatedToUsers
                };

                return Result<DepartmentStorageQuotaDto>.Success(dto);
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync(cancellationToken);
                _context.ChangeTracker.Clear();
                return Result<DepartmentStorageQuotaDto>.Failure(ex.Message);
            }
        });

        // Sau commit, ngoài execution strategy: phần quota tăng thêm có thể nằm trên tài khoản lưu trữ khác
        // (Google đã hết → OneDrive) → tạo folder phòng ban ở đó ngay. Best-effort.
        if (result.IsSuccess && _folderProvisioning != null)
            await _folderProvisioning.EnsureQuotaOwnerFoldersAsync(QuotaOwnerKind.Department, request.DepartmentId, cancellationToken);

        return result;
    }
}
