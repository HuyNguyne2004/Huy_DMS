using System.Security.Cryptography;
using System.Text;
using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Common.Services;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Application.Features.SystemAdmin.DTOs;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Data;
using static CleanArchCqrs.Application.Common.Utils.ByteFormatter;

namespace CleanArchCqrs.Application.Features.DepartmentAdmin.Commands.CreateEmployee;

public class CreateEmployeeCommandHandler : IRequestHandler<CreateEmployeeCommand, Result<CreateEmployeeResultDto>>
{
    // Phải ngắn hơn hẳn read_timeout 10s của Kong, nếu không client nhận 504 cho thao tác đã commit xong.
    private static readonly TimeSpan FolderProvisioningBudget = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ActivationEmailBudget = TimeSpan.FromSeconds(4);

    private readonly IApplicationDbContext _context;
    private readonly IEmailService _emailService;
    private readonly ICurrentUserService _currentUserService;
    private readonly IAccountFolderProvisioningService _folderProvisioning;
    private readonly IQuotaAllocationService _quotaAllocationService;
    private readonly IDepartmentAuthority _departmentAuthority;
    private readonly ILogger<CreateEmployeeCommandHandler> _logger;
    private readonly IIdentitySync _identitySync;
    private readonly IInvitationIssuer _invitationIssuer;
    private readonly IAuthorizationMutationCoordinator? _coordinator;

    public CreateEmployeeCommandHandler(
        IApplicationDbContext context,
        IEmailService emailService,
        ICurrentUserService currentUserService,
        IAccountFolderProvisioningService folderProvisioning,
        IQuotaAllocationService quotaAllocationService,
        IDepartmentAuthority departmentAuthority,
        ILogger<CreateEmployeeCommandHandler> logger,
        IIdentitySync? identitySync = null,
        IInvitationIssuer? invitationIssuer = null,
        IAuthorizationMutationCoordinator? coordinator = null)
    {
        _context = context;
        _emailService = emailService;
        _currentUserService = currentUserService;
        _folderProvisioning = folderProvisioning;
        _quotaAllocationService = quotaAllocationService;
        _departmentAuthority = departmentAuthority;
        _logger = logger;
        _identitySync = identitySync ?? new NoOpIdentitySync();
        _invitationIssuer = invitationIssuer ?? new NoOpInvitationIssuer();
        _coordinator = coordinator;
    }

    public async Task<Result<CreateEmployeeResultDto>> Handle(
        CreateEmployeeCommand request,
        CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        var ct = deadline.Token;

        var normalizedEmail = (request.Email ?? string.Empty).Trim().ToLowerInvariant();

        // 1. Kiểm tra quyền của người gọi: DepartmentAdmin của phòng hoặc TenantAdmin của tổ chức
        var callerRole = _currentUserService.Role;
        var callerTenantId = _currentUserService.TenantId;
        var callerDeptId = _currentUserService.DepartmentId;

        var department = await _context.Departments
            .AsNoTracking()
            .Include(d => d.Tenant)
            .FirstOrDefaultAsync(d => d.Id == request.DepartmentId, ct);

        if (department == null)
        {
            return Result<CreateEmployeeResultDto>.Failure($"Phòng ban với ID '{request.DepartmentId}' không tồn tại.");
        }

        if (!department.IsActive)
        {
            return Result<CreateEmployeeResultDto>.Failure($"Phòng ban '{department.Name}' hiện đang bị vô hiệu hóa.");
        }

        if (callerRole == "DepartmentAdmin")
        {
            if (!callerDeptId.HasValue && _currentUserService.UserId.HasValue)
            {
                callerDeptId = await _context.Users
                    .Where(u => u.Id == _currentUserService.UserId.Value)
                    .Select(u => u.DepartmentId)
                    .FirstOrDefaultAsync(ct);
            }

            if (!callerDeptId.HasValue || callerDeptId.Value != department.Id)
            {
                return Result<CreateEmployeeResultDto>.Failure("Bạn chỉ có quyền tạo nhân viên trong phòng ban của mình.");
            }
        }
        else if (callerRole == "TenantAdmin")
        {
            if (!callerTenantId.HasValue || callerTenantId.Value != department.TenantId)
            {
                return Result<CreateEmployeeResultDto>.Failure("Phòng ban không thuộc tổ chức của bạn.");
            }
        }
        else if (callerRole != "SystemAdmin")
        {
            return Result<CreateEmployeeResultDto>.Failure("Bạn không có quyền tạo nhân viên cho phòng ban.");
        }

        // 2. Kiểm tra trùng lặp email và tái sử dụng danh tính (Reactivation)
        var existingUser = await _context.Users
            .IgnoreQueryFilters()
            .Include(u => u.UserRoles)
            .FirstOrDefaultAsync(u => u.Email.ToLower() == normalizedEmail, ct);

        if (existingUser != null && existingUser.IsActive)
        {
            return Result<CreateEmployeeResultDto>.Failure($"Email '{request.Email}' đã tồn tại trong hệ thống.");
        }

        // 3. Kiểm tra hạn mức cơ bản
        long quotaToAllocate = request.StorageQuotaBytes ?? 0L; // Mặc định 0 B nếu chưa chỉ định

        if (quotaToAllocate < 0)
        {
            return Result<CreateEmployeeResultDto>.Failure("Hạn mức lưu trữ không được là số âm.");
        }

        // 4. Tìm vai trò 'Employee'
        var employeeRole = await _context.Roles
            .Include(r => r.RolePermissions)
                .ThenInclude(rp => rp.Permission)
            .FirstOrDefaultAsync(r => r.Name == "Employee", ct);

        if (employeeRole == null)
        {
            return Result<CreateEmployeeResultDto>.Failure("Vai trò 'Employee' chưa được định nghĩa trong hệ thống.");
        }

        // 5. Khởi tạo hoặc Tái kích hoạt tài khoản nhân viên
        // All accounts go through invitation-first flow (spec §2: no self-registration).
        // IsActive=true so Auth can process acceptance; Ready=false in Auth prevents login until accepted.
        User user;
        if (existingUser != null)
        {
            // Tái sử dụng danh tính (Reactivation): Giữ nguyên UserId cũ để đồng bộ 1-1 với Auth Service
            user = existingUser;
            user.FirstName = (request.FirstName ?? string.Empty).Trim();
            user.LastName = (request.LastName ?? string.Empty).Trim();
            user.PhoneNumber = string.IsNullOrWhiteSpace(request.PhoneNumber) ? null : request.PhoneNumber.Trim();
            user.TenantId = department.TenantId;
            user.DepartmentId = department.Id;
            user.IsActive = true;
            user.EmailConfirmed = false;
            user.CreatedByUserId = _currentUserService.UserId;
            user.AuthorizationVersion = checked(user.AuthorizationVersion + 1);
            user.UpdatedAt = DateTime.UtcNow;
        }
        else
        {
            user = new User
            {
                Id = Guid.NewGuid(),
                Email = (request.Email ?? string.Empty).Trim(),
                FirstName = (request.FirstName ?? string.Empty).Trim(),
                LastName = (request.LastName ?? string.Empty).Trim(),
                PhoneNumber = string.IsNullOrWhiteSpace(request.PhoneNumber) ? null : request.PhoneNumber.Trim(),
                TenantId = department.TenantId,
                DepartmentId = department.Id,
                IsActive = true,
                EmailConfirmed = false,
                CreatedByUserId = _currentUserService.UserId
            };
        }

        var hasEmployeeRole = user.UserRoles.Any(ur => ur.RoleId == employeeRole.Id);
        if (!hasEmployeeRole)
        {
            var newUserRole = new UserRole(Guid.NewGuid(), user.Id, employeeRole.Id);
            user.UserRoles.Add(newUserRole);
            _context.UserRoles.Add(newUserRole);
        }

        string? tokenString = null;

        // =========================================================================
        // BƯỚC 6: THỰC THI TRONG DATABASE TRANSACTION (CHỐNG RACE CONDITION KHI CẤP QUOTA)
        // =========================================================================
        var strategy = _context.Database.CreateExecutionStrategy();

        // BusinessRuleException (nghiệp vụ, không phải transient DB) propagate ra ngoài strategy,
        // được bắt ở tầng ngoài để trả message đúng về client.
        Result<CreateEmployeeResultDto> result;
        try
        {
            result = await strategy.ExecuteAsync(async () =>
            {
                await using var transaction = await _context.Database.BeginTransactionAsync(
                    IsolationLevel.ReadCommitted, ct);

                try
                {
                    if (existingUser == null)
                    {
                        await _context.Users.AddAsync(user, ct);
                    }

                    // Ghi AuditLog kèm DepartmentId
                    var auditLog = new AuditLog
                    {
                        Id = Guid.NewGuid(),
                        TenantId = department.TenantId,
                        DepartmentId = department.Id,
                        UserId = _currentUserService.UserId,
                        Action = "InviteEmployee",
                        EntityName = "User",
                        EntityId = user.Id,
                        Details = $"Tạo tài khoản nhân viên '{user.FullName}' trong phòng '{department.Name}'. Hạn mức: {FormatBytes(quotaToAllocate)}.",
                        CreatedAt = DateTime.UtcNow
                    };
                    _context.AuditLogs.Add(auditLog);

                    // Ghi audit tạm quản lý nếu TenantAdmin đang tạm quản lý phòng này
                    if (callerRole == "TenantAdmin" && _currentUserService.UserId.HasValue)
                    {
                        var actingRole = await _departmentAuthority.GetActingRoleAsync(
                            _currentUserService.UserId.Value, department.Id, ct);
                        _departmentAuthority.AddInterimAuditIfNeeded(actingRole, department.Id,
                            "InviteEmployee", "User", user.Id,
                            $"Tạo tài khoản nhân viên '{user.FullName}' trong phòng '{department.Name}'.");
                    }

                    // Lưu user trước để QuotaAllocationService có thể tra cứu DepartmentId của user.
                    await _context.SaveChangesAsync(ct);

                    // Cấp quota theo công thức phòng ban — BusinessRuleException nếu vượt free.
                    if (quotaToAllocate > 0)
                    {
                        await _quotaAllocationService.SetTotalAsync(
                            QuotaOwnerKind.User,
                            user.Id,
                            quotaToAllocate,
                            ct);

                        // T-31: ghi lịch sử cấp quota ban đầu.
                        await _context.QuotaHistories.AddAsync(new QuotaHistory
                        {
                            Id = Guid.NewGuid(),
                            AccountId = user.Id,
                            QuotaRequestId = null,
                            EventType = Domain.Enums.QuotaHistoryEventType.InitialGrant,
                            OldQuotaBytes = 0,
                            NewQuotaBytes = quotaToAllocate,
                            Note = "Cấp quota ban đầu khi tạo tài khoản Employee.",
                            OccurredAt = DateTime.UtcNow
                        }, ct);
                    }

                    // All accounts go through invitation-first flow — issue invitation token.
                    tokenString = await _invitationIssuer.IssueAsync(user, "EmployeeInvitation", TimeSpan.FromHours(48), ct);
                    await _context.SaveChangesAsync(ct);
                    await transaction.CommitAsync(ct);

                    return Result<CreateEmployeeResultDto>.Success(
                        new CreateEmployeeResultDto(UserDto.FromEntity(user), ActivationEmailSent: false));
                }
                catch (BusinessRuleException bex)
                {
                    // Lỗi nghiệp vụ (vượt hạn mức, v.v.) — trả message trực tiếp về client.
                    await transaction.RollbackAsync(ct);
                    _context.ChangeTracker.Clear();
                    return Result<CreateEmployeeResultDto>.Failure(bex.Message);
                }
                catch (Exception ex)
                {
                    await transaction.RollbackAsync(ct);
                    _context.ChangeTracker.Clear();
                    _logger.LogError(ex, "Lỗi khi tạo nhân viên mới cho phòng ban {DepartmentId}", request.DepartmentId);
                    return Result<CreateEmployeeResultDto>.Failure("Đã xảy ra lỗi trong quá trình tạo tài khoản nhân viên. Vui lòng thử lại sau.");
                }
            });
        }
        catch (BusinessRuleException ex)
        {
            // Fallback: nếu strategy re-throws (ví dụ production DB với retry strategy).
            _context.ChangeTracker.Clear();
            return Result<CreateEmployeeResultDto>.Failure(ex.Message);
        }

        if (!result.IsSuccess)
        {
            return result;
        }

        // Đồng bộ Scope phòng ban lên Redis
        if (_coordinator != null)
        {
            var deptScopeKey = $"department:{department.Id}";
            var deptHashKey = ComputeHash256($"create-employee:{user.Id:N}:{user.AuthorizationVersion}");
            await _coordinator.ExecuteAsync(
                new MutationRequest(deptScopeKey, deptHashKey, deptHashKey),
                _currentUserService.UserId ?? Guid.Empty,
                _ => Task.CompletedTask,
                ct);
        }

        // T-34: tạo folder {tenant.Code}-{department.Code}-{user.Id} trong folder Department, lưu vào User.
        // Service không ném lỗi — lỗi provider chỉ đánh dấu ProvisioningState = Failed.
        // Hết ngân sách thì FolderProvisioningRetryWorker tạo nốt (ProvisionAsync idempotent).
        using var folderBudget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        folderBudget.CancelAfter(FolderProvisioningBudget);
        await _folderProvisioning.ProvisionAsync(user.Id, folderBudget.Token);

        // Gửi email sau khi commit transaction thành công (tránh giữ transaction khi gọi SMTP)
        var activationEmailSent = false;
        if (!string.IsNullOrEmpty(tokenString))
        {
            try
            {
                // Ngân sách riêng, không dùng `ct`: deadline 10s dùng chung có thể đã cạn vì các bước
                // trước, khiến MailKit hủy ngay và lời mời mất âm thầm.
                using var emailBudget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                emailBudget.CancelAfter(ActivationEmailBudget);
                await _emailService.SendUserActivationEmailAsync(
                    toEmail: user.Email,
                    recipientName: user.FullName,
                    token: tokenString,
                    cancellationToken: emailBudget.Token);
                activationEmailSent = true;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Gửi email kích hoạt cho nhân viên {Email} thất bại.", user.Email);
            }
        }

        // Tối ưu loại bỏ Double Fetch: Ánh xạ UserDto trực tiếp từ các thực thể đã có sẵn trong bộ nhớ RAM
        user.Department = department;
        user.Tenant = department.Tenant;
        user.UserRoles.First().Role = employeeRole;

        return Result<CreateEmployeeResultDto>.Success(
            new CreateEmployeeResultDto(UserDto.FromEntity(user), activationEmailSent));
    }

    private static string ComputeHash256(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
