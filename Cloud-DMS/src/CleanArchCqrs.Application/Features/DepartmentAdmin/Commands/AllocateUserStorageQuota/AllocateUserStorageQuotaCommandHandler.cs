using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.DepartmentAdmin.DTOs;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.Quota.Locking;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Data;
using static CleanArchCqrs.Application.Common.Utils.ByteFormatter;

namespace CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.AllocateUserStorageQuota;

public class AllocateUserStorageQuotaCommandHandler : IRequestHandler<AllocateUserStorageQuotaCommand, Result<UserStorageQuotaDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly IQuotaAllocationService _quotaAllocationService;
    private readonly IQuotaLockMonitor? _lockMonitor;
    private readonly IDepartmentAuthority? _departmentAuthority;
    private readonly ILogger<AllocateUserStorageQuotaCommandHandler> _logger;
    private readonly IAccountFolderProvisioningService? _folderProvisioning;

    public AllocateUserStorageQuotaCommandHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        IQuotaAllocationService quotaAllocationService,
        IDepartmentAuthority departmentAuthority,
        ILogger<AllocateUserStorageQuotaCommandHandler> logger)
        : this(context, currentUserService, quotaAllocationService, null, departmentAuthority, logger) {}

    public AllocateUserStorageQuotaCommandHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        IQuotaAllocationService quotaAllocationService,
        IQuotaLockMonitor? lockMonitor = null,
        IDepartmentAuthority? departmentAuthority = null,
        ILogger<AllocateUserStorageQuotaCommandHandler>? logger = null,
        IAccountFolderProvisioningService? folderProvisioning = null)
    {
        _folderProvisioning = folderProvisioning;
        _context = context;
        _currentUserService = currentUserService;
        _quotaAllocationService = quotaAllocationService;
        _lockMonitor = lockMonitor;
        _departmentAuthority = departmentAuthority;
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<AllocateUserStorageQuotaCommandHandler>.Instance;
    }

    public async Task<Result<UserStorageQuotaDto>> Handle(
        AllocateUserStorageQuotaCommand request,
        CancellationToken cancellationToken)
    {

        //Thiết lập thời gian chạy tối đa cho tác vị là 10s 
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var ct = deadline.Token;

        if (request.QuotaBytes < 0)
        {
            return Result<UserStorageQuotaDto>.Failure("Hạn mức lưu trữ không được là số âm.");
        }

        // Tìm kiếm phòng ban 
        var department = await _context.Departments
            .AsNoTracking()
            .FirstOrDefaultAsync(d => d.Id == request.DepartmentId, ct);

        if (department == null)
        {
            return Result<UserStorageQuotaDto>.Failure("Không tìm thấy thông tin Phòng ban.");
        }

        DepartmentActingRole actingRole;
        try
        {
            actingRole = _departmentAuthority != null ? await _departmentAuthority.EnsureCanActAsLeadAsync(request.DepartmentId, ct) : DepartmentActingRole.Lead;
        }
        catch (DriveAccessDeniedException ex)
        {
            return Result<UserStorageQuotaDto>.Failure(ex.Message);
        }
        // Giúp tự động thử lại (retry) nếu có lỗi kết nối tạm thời với database.
        var strategy = _context.Database.CreateExecutionStrategy();

        // Tự đông chạy lại khối code vài lần nếu có lỗi 
        var result = await strategy.ExecuteAsync(async () =>
        {
            // Mở một phiên giao dịch Serializable để đảm bảo nhất quán khi phân bổ quota
            await using var transaction = await _context.Database.BeginTransactionAsync(
                IsolationLevel.Serializable, ct);

            try
            {
                var user = await _context.Users
                    .Include(u => u.Department)
                    .FirstOrDefaultAsync(u => u.Id == request.UserId, ct);

                if (user == null)
                {
                    // Hủy phiên giao dịch này nếu có lỗi 
                    await transaction.RollbackAsync(cancellationToken);
                    return Result<UserStorageQuotaDto>.Failure("Không tìm thấy thông tin người dùng.");
                }

                if (user.TenantId != department.TenantId)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    return Result<UserStorageQuotaDto>.Failure("Người dùng không thuộc tổ chức này.");
                }

                if (!user.DepartmentId.HasValue || user.DepartmentId.Value != department.Id)
                {
                    await transaction.RollbackAsync(ct);
                    return Result<UserStorageQuotaDto>.Failure("Người dùng không thuộc phòng ban được chỉ định.");
                }

                // Lấy quota hiện tại của user (nếu có) để ghi audit log
                var userQuota = await _context.UserStorageQuotas
                    .FirstOrDefaultAsync(q => q.UserId == user.Id, ct);
                long oldQuota = userQuota?.QuotaBytes ?? 0;

                await _quotaAllocationService.SetTotalAsync(
                    QuotaOwnerKind.User,
                    user.Id,
                    request.QuotaBytes,
                    ct);

                // Re-fetch after service writes
                userQuota = await _context.UserStorageQuotas
                    .FirstOrDefaultAsync(q => q.UserId == user.Id, ct);

                // Ghi AuditLog kèm DepartmentId
                var auditLog = new AuditLog
                {
                    Id = Guid.NewGuid(),
                    TenantId = user.TenantId,
                    DepartmentId = department.Id,
                    UserId = _currentUserService.UserId,
                    Action = "AllocateUserQuota",
                    EntityName = "UserStorageQuota",
                    EntityId = user.Id,
                    Details = $"Điều chỉnh hạn mức lưu trữ của nhân viên '{user.FullName}' ({department.Name}) từ {FormatBytes(oldQuota)} thành {FormatBytes(request.QuotaBytes)}.",
                    CreatedAt = DateTime.UtcNow
                };
                _context.AuditLogs.Add(auditLog);

                if (_departmentAuthority != null) _departmentAuthority.AddInterimAuditIfNeeded(
                    actingRole,
                    department.Id,
                    "AllocateUserQuota",
                    "UserStorageQuota",
                    user.Id,
                    $"Điều chỉnh hạn mức lưu trữ của nhân viên '{user.FullName}' ({department.Name}) từ {FormatBytes(oldQuota)} thành {FormatBytes(request.QuotaBytes)}.");

                await _context.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);

                // Task 11: kiểm tra khoá/mở khoá sau khi điều chỉnh quota người dùng
                if (_lockMonitor != null) await _lockMonitor.ReevaluateAsync(new LockReevaluation(
                    department.TenantId,
                    department.Id,
                    new[] { new QuotaOwnerRef(QuotaOwnerKind.User, request.UserId) },
                    true), ct);

                var dto = new UserStorageQuotaDto
                {
                    UserId = user.Id,
                    FullName = user.FullName,
                    Email = user.Email,
                    DepartmentId = department.Id,
                    DepartmentName = department.Name,
                    QuotaBytes = userQuota.QuotaBytes,
                    UsedBytes = userQuota.UsedBytes
                };

                return Result<UserStorageQuotaDto>.Success(dto);
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync(ct);
                _context.ChangeTracker.Clear();
                _logger.LogError(ex, "Lỗi khi phân bổ hạn mức lưu trữ cho User {UserId} trong Department {DepartmentId}", request.UserId, request.DepartmentId);
                return Result<UserStorageQuotaDto>.Failure("Đã xảy ra lỗi trong quá trình điều phối hạn mức lưu trữ. Vui lòng thử lại sau.");
            }
        });

        // Sau commit, ngoài execution strategy: tạo folder cá nhân trên tài khoản lưu trữ mới nếu phần quota
        // vừa cấp nằm ở đó. Dùng cancellationToken gốc — deadline 10s chỉ dành cho transaction. Best-effort.
        if (result.IsSuccess && _folderProvisioning != null)
            await _folderProvisioning.EnsureQuotaOwnerFoldersAsync(QuotaOwnerKind.User, request.UserId, cancellationToken);

        return result;
    }
}
