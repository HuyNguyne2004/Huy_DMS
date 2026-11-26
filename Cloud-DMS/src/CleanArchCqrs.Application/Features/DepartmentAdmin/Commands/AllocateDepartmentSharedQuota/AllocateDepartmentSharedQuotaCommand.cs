using System.Data;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.DepartmentAdmin.DTOs;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.Quota.Locking;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.AllocateDepartmentSharedQuota;

/// <summary>
/// Đặt hạn mức kho dùng chung của phòng ban. Chỉ DepartmentAdmin của đúng phòng ban.
/// </summary>
public record AllocateDepartmentSharedQuotaCommand(
    Guid DepartmentId,
    long QuotaBytes
) : IRequest<Result<DepartmentSharedQuotaDto>>;

public class AllocateDepartmentSharedQuotaCommandHandler
    : IRequestHandler<AllocateDepartmentSharedQuotaCommand, Result<DepartmentSharedQuotaDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly IQuotaAllocationService _quotaAllocationService;
    private readonly IQuotaPlacementService _quotaPlacementService;
    private readonly IQuotaLockMonitor? _lockMonitor;
    private readonly IDepartmentAuthority? _departmentAuthority;
    private readonly IAccountFolderProvisioningService? _folderProvisioning;

    public AllocateDepartmentSharedQuotaCommandHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        IQuotaAllocationService quotaAllocationService,
        IQuotaPlacementService quotaPlacementService,
        IDepartmentAuthority departmentAuthority)
        : this(context, currentUserService, quotaAllocationService, quotaPlacementService, null, departmentAuthority) {}

    public AllocateDepartmentSharedQuotaCommandHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        IQuotaAllocationService quotaAllocationService,
        IQuotaPlacementService quotaPlacementService,
        IQuotaLockMonitor? lockMonitor = null,
        IDepartmentAuthority? departmentAuthority = null,
        IAccountFolderProvisioningService? folderProvisioning = null)
    {
        _context = context;
        _currentUserService = currentUserService;
        _quotaAllocationService = quotaAllocationService;
        _quotaPlacementService = quotaPlacementService;
        _lockMonitor = lockMonitor;
        _departmentAuthority = departmentAuthority;
        _folderProvisioning = folderProvisioning;
    }

    public async Task<Result<DepartmentSharedQuotaDto>> Handle(
        AllocateDepartmentSharedQuotaCommand request,
        CancellationToken cancellationToken)
    {
        if (request.QuotaBytes < 0)
            return Result<DepartmentSharedQuotaDto>.Failure("Hạn mức dung lượng không được là số âm.");

        // Kiểm tra quyền: DepartmentAdmin của đúng phòng ban, hoặc TenantAdmin khi phòng khuyết
        try
        {
            if (_departmentAuthority != null) await _departmentAuthority.EnsureCanActAsLeadAsync(request.DepartmentId, cancellationToken);
        }
        catch (DriveAccessDeniedException ex)
        {
            return Result<DepartmentSharedQuotaDto>.Failure(ex.Message);
        }

        var strategy = _context.Database.CreateExecutionStrategy();

        var result = await strategy.ExecuteAsync(async () =>
        {
            _context.ChangeTracker.Clear();
            await using var transaction = await _context.Database.BeginTransactionAsync(
                IsolationLevel.Serializable, cancellationToken);

            try
            {
                var department = await _context.Departments
                    .FirstOrDefaultAsync(d => d.Id == request.DepartmentId, cancellationToken);

                if (department == null)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return Result<DepartmentSharedQuotaDto>.Failure("Không tìm thấy thông tin Phòng ban.");
                }

                await _quotaAllocationService.SetTotalAsync(
                    QuotaOwnerKind.DepartmentShared,
                    request.DepartmentId,
                    request.QuotaBytes,
                    cancellationToken);

                await _context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                // Task 11: kiểm tra khoá/mở khoá sau khi điều chỉnh quota kho dùng chung
                if (_lockMonitor != null) await _lockMonitor.ReevaluateAsync(new LockReevaluation(
                    department.TenantId,
                    request.DepartmentId,
                    new[] { new QuotaOwnerRef(QuotaOwnerKind.DepartmentShared, request.DepartmentId) },
                    true), cancellationToken);

                // Re-read to get updated values after service writes.
                department = await _context.Departments
                    .FirstOrDefaultAsync(d => d.Id == request.DepartmentId, cancellationToken)
                    ?? department;

                var driveRef = new DriveRef(DriveKind.DepartmentShared, department.Id, department.TenantId, department.Id);
                var isUploadLocked = await _quotaPlacementService.IsUploadLockedAsync(driveRef, cancellationToken);

                return Result<DepartmentSharedQuotaDto>.Success(new DepartmentSharedQuotaDto
                {
                    DepartmentId = department.Id,
                    DepartmentName = department.Name,
                    SharedQuotaBytes = department.SharedQuotaBytes,
                    SharedUsedBytes = department.SharedUsedBytes,
                    IsUploadLocked = isUploadLocked
                });
            }
            catch (BusinessRuleException ex)
            {
                await transaction.RollbackAsync(cancellationToken);
                _context.ChangeTracker.Clear();
                return Result<DepartmentSharedQuotaDto>.Failure(ex.Message);
            }
            catch
            {
                await transaction.RollbackAsync(cancellationToken);
                _context.ChangeTracker.Clear();
                return Result<DepartmentSharedQuotaDto>.Failure("Đã xảy ra lỗi, vui lòng thử lại.");
            }
        });

        // Sau commit, ngoài execution strategy (retry không gọi provider lặp): tạo folder kho chung
        // trên tài khoản lưu trữ mới nếu phần quota vừa cấp nằm ở đó. Best-effort.
        if (result.IsSuccess && _folderProvisioning != null)
            await _folderProvisioning.EnsureQuotaOwnerFoldersAsync(QuotaOwnerKind.DepartmentShared, request.DepartmentId, cancellationToken);

        return result;
    }
}
