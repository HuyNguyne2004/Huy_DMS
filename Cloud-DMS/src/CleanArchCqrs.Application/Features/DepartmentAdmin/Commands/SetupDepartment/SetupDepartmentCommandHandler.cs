using System.Security.Cryptography;
using System.Text;
using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Common.Services;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Application.Features.TenantAdmin.DTOs;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using System.Data;
using static CleanArchCqrs.Application.Common.Utils.ByteFormatter;

namespace CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.SetupDepartment;

public class SetupDepartmentCommandHandler : IRequestHandler<SetupDepartmentCommand, Result<DepartmentDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly IAccountFolderProvisioningService _folderProvisioning;
    private readonly IQuotaAllocationService _quotaAllocationService;
    private readonly IPendingQuotaRequestCanceller _pendingCanceller;
    private readonly IQuotaNotificationService _quotaNotifier;
    private readonly IAuthorizationMutationCoordinator? _coordinator;
    private readonly IIdentitySync? _identitySync;

    public SetupDepartmentCommandHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        IAccountFolderProvisioningService folderProvisioning,
        IQuotaAllocationService quotaAllocationService,
        IPendingQuotaRequestCanceller pendingCanceller,
        IQuotaNotificationService quotaNotifier,
        IAuthorizationMutationCoordinator? coordinator = null,
        IIdentitySync? identitySync = null)
    {
        _context = context;
        _currentUserService = currentUserService;
        _folderProvisioning = folderProvisioning;
        _quotaAllocationService = quotaAllocationService;
        _pendingCanceller = pendingCanceller;
        _quotaNotifier = quotaNotifier;
        _coordinator = coordinator;
        _identitySync = identitySync;
    }

    public async Task<Result<DepartmentDto>> Handle(
        SetupDepartmentCommand request,
        CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var ct = deadline.Token;

        var userId = _currentUserService.UserId;
        var tenantId = _currentUserService.TenantId;

        if (!userId.HasValue || !tenantId.HasValue)
        {
            return Result<DepartmentDto>.Failure("Yêu cầu không hợp lệ: Chưa xác thực danh tính người dùng hoặc tổ chức.");
        }

        var user = await _context.Users
            .Include(u => u.Tenant)
            .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(u => u.Id == userId.Value, ct);

        if (user == null)
        {
            return Result<DepartmentDto>.Failure("Không tìm thấy thông tin người dùng.");
        }

        var roles = user.UserRoles
            .Where(ur => ur.Role != null)
            .Select(ur => ur.Role.Name)
            .ToList();

        if (!roles.Contains("DepartmentAdmin"))
        {
            return Result<DepartmentDto>.Failure("Chỉ tài khoản Trưởng phòng (Department Admin) mới có quyền tự thiết lập phòng ban.");
        }

        if (user.DepartmentId.HasValue)
        {
            return Result<DepartmentDto>.Failure("Tài khoản của bạn đã được gắn với một Phòng ban, không thể thiết lập thêm phòng ban mới.");
        }

        var normalizedCode = (request.Code ?? string.Empty).Trim().ToUpperInvariant();

        // 1. Kiểm tra mã phòng ban trùng lặp trong Tenant
        var codeExists = await _context.Departments
            .AnyAsync(d => d.TenantId == tenantId.Value && d.Code == normalizedCode, ct);

        if (codeExists)
        {
            return Result<DepartmentDto>.Failure($"Mã phòng ban '{normalizedCode}' đã tồn tại trong tổ chức của bạn.");
        }

        // 2. Lấy vùng nhớ Quota từ ví tạm mà Tenant Admin đã cấp cho Trưởng phòng nắm giữ
        var adminQuota = await _context.UserStorageQuotas
            .FirstOrDefaultAsync(q => q.UserId == user.Id, ct);

        if (adminQuota == null || adminQuota.QuotaBytes <= 0)
        {
            return Result<DepartmentDto>.Failure("Tài khoản của bạn chưa được cấp hạn mức lưu trữ (Quota). Vui lòng liên hệ Quản trị viên tổ chức để được cấp dung lượng.");
        }

        long departmentQuotaBytes = adminQuota.QuotaBytes;

        // 3. Khởi tạo thực thể Phòng ban mới
        var department = new Department
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId.Value,
            Name = (request.Name ?? string.Empty).Trim(),
            Code = normalizedCode,
            Description = request.Description?.Trim(),
            RetentionDays = request.RetentionDays > 0 ? request.RetentionDays : 30,
            StorageQuotaBytes = departmentQuotaBytes,
            StorageUsedBytes = 0,
            IsActive = true
        };

        // 4. Cập nhật Hạn mức cá nhân do Trưởng phòng tự chọn giữ lại cho mình
        long personalQuota;
        if (request.AdminPersonalQuotaGB.HasValue)
        {
            if (request.AdminPersonalQuotaGB.Value < 0)
            {
                return Result<DepartmentDto>.Failure("Hạn mức cá nhân giữ lại không được là số âm.");
            }
            personalQuota = (long)(request.AdminPersonalQuotaGB.Value * 1024 * 1024 * 1024);
        }
        else if (request.AdminPersonalQuotaBytes.HasValue)
        {
            if (request.AdminPersonalQuotaBytes.Value < 0)
            {
                return Result<DepartmentDto>.Failure("Hạn mức cá nhân giữ lại không được là số âm.");
            }
            personalQuota = request.AdminPersonalQuotaBytes.Value;
        }
        else
        {
            // Mặc định giữ lại 1 GB (hoặc toàn bộ nếu phòng ban nhỏ hơn 1 GB)
            personalQuota = Math.Min(departmentQuotaBytes, 1L * 1024 * 1024 * 1024);
        }

        // Kiểm tra: Hạn mức cá nhân giữ lại không được vượt quá tổng dung lượng của phòng ban
        if (personalQuota > departmentQuotaBytes)
        {
            return Result<DepartmentDto>.Failure(
                $"Hạn mức cá nhân giữ lại ({FormatBytes(personalQuota)}) không được vượt quá tổng dung lượng của phòng ban ({FormatBytes(departmentQuotaBytes)}).");
        }

        var strategy = _context.Database.CreateExecutionStrategy();
        IReadOnlyList<QuotaRequest> cancelledRequests = Array.Empty<QuotaRequest>();

        var result = await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await _context.Database.BeginTransactionAsync(
                IsolationLevel.Serializable, ct);

            try
            {
                await _context.Departments.AddAsync(department, ct);

                // Gắn Trưởng phòng vào Phòng ban vừa tạo
                user.DepartmentId = department.Id;
                user.Department = department;
                user.AuthorizationVersion = checked(user.AuthorizationVersion + 1);
                if (_identitySync != null)
                {
                    await _identitySync.EnqueueProvisionAsync(user, ct);
                }

                // DepartmentId từ null → có giá trị: người duyệt và nguồn cấp thay đổi, huỷ request đang chờ.
                cancelledRequests = await _pendingCanceller.CancelPendingForRequesterAsync(
                    user.Id, PendingQuotaCancelReasons.DepartmentChanged, user.Id, ct);

                if (adminQuota != null)
                {
                    adminQuota.DepartmentId = department.Id;
                }

                // Cấp QuotaAllocation cho Department từ cây Quota của Tenant
                await _quotaAllocationService.SetTotalAsync(
                    QuotaOwnerKind.Department,
                    department.Id,
                    departmentQuotaBytes,
                    ct);

                // Lưu Department và QuotaAllocations của Department vào DB (bên trong transaction)
                // để bước cấp cho User tiếp theo có thể load được QuotaAllocations của Department từ CSDL.
                await _context.SaveChangesAsync(ct);

                // Cấp QuotaAllocation cá nhân cho Trưởng phòng (User) từ Department
                if (personalQuota > 0)
                {
                    await _quotaAllocationService.SetTotalAsync(
                        QuotaOwnerKind.User,
                        user.Id,
                        personalQuota,
                        ct);
                }
                else if (adminQuota != null)
                {
                    adminQuota.QuotaBytes = 0;
                }

                // Ghi AuditLog
                var auditLog = new AuditLog
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId.Value,
                    DepartmentId = department.Id,
                    UserId = user.Id,
                    Action = "SetupDepartment",
                    EntityName = "Department",
                    EntityId = department.Id,
                    Details = $"Trưởng phòng '{user.FullName}' đã tự thiết lập phòng ban '{department.Name}' ({department.Code}) với tổng vùng nhớ {FormatBytes(departmentQuotaBytes)}, thời hạn lưu trữ tệp: {department.RetentionDays} ngày. Hạn mức cá nhân Trưởng phòng: {FormatBytes(personalQuota)}.",
                    CreatedAt = DateTime.UtcNow
                };
                _context.AuditLogs.Add(auditLog);

                await _context.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            }
            catch (BusinessRuleException brex)
            {
                await transaction.RollbackAsync(ct);
                _context.ChangeTracker.Clear();
                return Result<DepartmentDto>.Failure(brex.Message);
            }
            catch (DbUpdateException)
            {
                await transaction.RollbackAsync(ct);
                _context.ChangeTracker.Clear();
                return Result<DepartmentDto>.Failure($"Không thể lưu phòng ban. Mã phòng '{department.Code}' hoặc Tên phòng '{department.Name}' có thể đã tồn tại trong hệ thống.");
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync(ct);
                _context.ChangeTracker.Clear();
                return Result<DepartmentDto>.Failure($"Đã xảy ra lỗi khi thiết lập phòng ban: {ex.Message}");
            }

            // T-34: phòng ban self-setup vừa ra đời → tạo folder trên provider sau khi transaction hoàn tất
            await _folderProvisioning.ProvisionAsync(user.Id, cancellationToken);

            // Đồng bộ Scope phòng ban mới lên Redis
            if (_coordinator != null)
            {
                var deptScopeKey = $"department:{department.Id}";
                var deptHashKey = ComputeHash256($"setup-department:{department.Id:N}:{user.AuthorizationVersion}");
                await _coordinator.ExecuteAsync(
                    new MutationRequest(deptScopeKey, deptHashKey, deptHashKey),
                    user.Id,
                    _ => Task.CompletedTask,
                    ct);
            }

            var dto = new DepartmentDto
            {
                Id = department.Id,
                TenantId = department.TenantId,
                Name = department.Name,
                Code = department.Code,
                Description = department.Description,
                IsActive = department.IsActive,
                HeadCount = 1,
                Lead = user.FullName,
                AdminEmail = user.Email,
                StorageQuotaBytes = department.StorageQuotaBytes,
                StorageUsedBytes = department.StorageUsedBytes,
                RetentionDays = department.RetentionDays,
                CreatedAt = department.CreatedAt
            };

            return Result<DepartmentDto>.Success(dto);
        });

        await PendingQuotaCancelNotifier.NotifyAsync(
            _context, _quotaNotifier, cancelledRequests, PendingQuotaCancelReasons.DepartmentChanged, CancellationToken.None);

        return result;
    }

    private static string ComputeHash256(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
