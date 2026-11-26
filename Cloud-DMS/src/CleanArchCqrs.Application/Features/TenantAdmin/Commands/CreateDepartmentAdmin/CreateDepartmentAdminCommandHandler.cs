using System.Security.Cryptography;
using System.Text;
using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Common.Services;
using CleanArchCqrs.Application.Features.SystemAdmin.DTOs;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using static CleanArchCqrs.Application.Common.Utils.ByteFormatter;

namespace CleanArchCqrs.Application.Features.TenantAdmin.Commands.CreateDepartmentAdmin;

/// <summary>
/// Handler xử lý tạo tài khoản Trưởng phòng (Department Admin) bởi Quản trị viên tổ chức (Tenant Admin).
/// Hỗ trợ cả 2 mô hình:
/// 1. Gán ngay vào phòng ban đã có sẵn (nếu truyền DepartmentId).
/// 2. Cấp trước một vùng nhớ (Quota) để Trưởng phòng tự thiết lập phòng ban sau (Self-Setup).
/// Đồng thời hỗ trợ gửi Email kích hoạt tài khoản qua Gmail (nếu mật khẩu để trống).
/// </summary>
public class CreateDepartmentAdminCommandHandler : IRequestHandler<CreateDepartmentAdminCommand, Result<UserDto>>
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, SemaphoreSlim> _departmentLocks = new();

    private readonly IApplicationDbContext _context;
    private readonly IEmailService _emailService;
    private readonly ICurrentUserService _currentUserService;
    private readonly IAccountFolderProvisioningService _folderProvisioning;
    private readonly IQuotaAllocationService _quotaAllocationService;
    private readonly ILogger<CreateDepartmentAdminCommandHandler> _logger;
    private readonly IIdentitySync _identitySync;
    private readonly IInvitationIssuer _invitationIssuer;
    private readonly IAuthorizationMutationCoordinator? _coordinator;

    public CreateDepartmentAdminCommandHandler(
        IApplicationDbContext context,
        IEmailService emailService,
        ICurrentUserService currentUserService,
        IAccountFolderProvisioningService folderProvisioning,
        ILogger<CreateDepartmentAdminCommandHandler> logger)
        : this(context, emailService, currentUserService, folderProvisioning, null, logger, null, null, null) {}

    public CreateDepartmentAdminCommandHandler(
        IApplicationDbContext context,
        IEmailService emailService,
        ICurrentUserService currentUserService,
        IAccountFolderProvisioningService folderProvisioning,
        IQuotaAllocationService? quotaAllocationService = null,
        ILogger<CreateDepartmentAdminCommandHandler>? logger = null,
        IIdentitySync? identitySync = null,
        IInvitationIssuer? invitationIssuer = null,
        IAuthorizationMutationCoordinator? coordinator = null)
    {
        _context = context;
        _emailService = emailService;
        _currentUserService = currentUserService;
        _folderProvisioning = folderProvisioning;
        _quotaAllocationService = quotaAllocationService ?? new CleanArchCqrs.Application.Features.Quota.Allocation.QuotaAllocationService(context);
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<CreateDepartmentAdminCommandHandler>.Instance;
        _identitySync = identitySync ?? new NoOpIdentitySync();
        _invitationIssuer = invitationIssuer ?? new NoOpInvitationIssuer();
        _coordinator = coordinator;
    }

    public async Task<Result<UserDto>> Handle(
        CreateDepartmentAdminCommand request,
        CancellationToken cancellationToken)
    {
        var normalizedEmail = request.Email.Trim().ToLowerInvariant();

        // =========================================================================
        // BƯỚC 1: KIỂM TRA TRÙNG LẶP EMAIL VÀ TÁI SỬ DỤNG DANH TÍNH (P2-01 / BUG-01)
        // - Chỉ chặn nếu tài khoản đang hoạt động (IsActive = true).
        // - Nếu đã bị vô hiệu hóa (IsActive = false), cho phép tái sử dụng danh tính (Reactivation).
        // =========================================================================
        var existingUser = await _context.Users
            .IgnoreQueryFilters()
            .Include(u => u.UserRoles)
            .FirstOrDefaultAsync(u => u.Email.ToLower() == normalizedEmail, cancellationToken);

        if (existingUser != null && existingUser.IsActive)
        {
            return Result<UserDto>.Failure($"Email '{request.Email}' đã tồn tại trong hệ thống.");
        }

        // =========================================================================
        // BƯỚC 2: XÁC THỰC TỔ CHỨC (TENANT)
        // Kiểm tra Tenant có tồn tại trong CSDL và đang ở trạng thái hoạt động (Active) hay không.
        // =========================================================================
        var tenant = await _context.Tenants
            .FirstOrDefaultAsync(t => t.Id == request.TenantId, cancellationToken);

        if (tenant == null)
        {
            return Result<UserDto>.Failure($"Tổ chức (Tenant) với ID '{request.TenantId}' không tồn tại.");
        }

        if (!tenant.IsActive)
        {
            return Result<UserDto>.Failure($"Tổ chức '{tenant.Name}' hiện đang bị vô hiệu hóa.");
        }

        // =========================================================================
        // BƯỚC 3: KIỂM TRA PHÒNG BAN (NẾU CÓ TRUYỀN)
        // - Không bắt buộc truyền: Trưởng phòng có thể tự tạo phòng ban sau khi đăng nhập.
        // - Nếu có truyền: Kiểm tra phòng ban phải thuộc tổ chức này và đang hoạt động.
        // =========================================================================
        Department? department = null;
        if (request.DepartmentId.HasValue && request.DepartmentId.Value != Guid.Empty)
        {
            department = await _context.Departments
                .FirstOrDefaultAsync(d => d.Id == request.DepartmentId.Value && d.TenantId == tenant.Id, cancellationToken);

            if (department == null)
            {
                return Result<UserDto>.Failure($"Phòng ban với ID '{request.DepartmentId}' không tồn tại trong tổ chức.");
            }

            if (!department.IsActive)
            {
                return Result<UserDto>.Failure($"Phòng ban '{department.Name}' hiện đang bị vô hiệu hóa.");
            }
        }

        // =========================================================================
        // BƯỚC 3.1: FAIL-FAST KIỂM TRA PHÒNG BAN ĐÃ CÓ TRƯỞNG PHÒNG CHƯA
        // Chặn sớm trước khi vào vùng tranh chấp (Semaphore) để tránh giữ lock không cần thiết
        // =========================================================================
        if (department != null)
        {
            var alreadyHasAdmin = await _context.Users
                .AnyAsync(u => u.DepartmentId == department.Id
                            && u.UserRoles.Any(ur => ur.Role.Name == "DepartmentAdmin"), cancellationToken);
            if (alreadyHasAdmin)
            {
                return Result<UserDto>.Failure($"Phòng ban '{department.Name}' hiện đã có Trưởng phòng quản lý. Mỗi phòng ban chỉ được bổ nhiệm một Trưởng phòng.");
            }
        }

        // =========================================================================
        // BƯỚC 4: KIỂM TRA TRƯỞNG PHÒNG ĐÃ TỒN TẠI & TÍNH TOÁN QUOTA (P2-05 / BUG-11)
        // Áp dụng Semaphore concurrency lock siêu ngắn theo DepartmentId để chặn race condition
        // =========================================================================
        SemaphoreSlim? deptLock = null;
        if (department != null)
        {
            deptLock = _departmentLocks.GetOrAdd(department.Id, _ => new SemaphoreSlim(1, 1));
            await deptLock.WaitAsync(cancellationToken);
        }

        User user;
        string tokenString;
        try
        {
            long personalQuotaBytes = 0L;

            if (department != null)
            {
                // 4.1. Double-check kiểm tra xem phòng ban đã có Trưởng phòng chưa (chống Race Condition)
                var existingDeptAdmin = await _context.Users
                    .AnyAsync(u => u.DepartmentId == department.Id
                                && u.UserRoles.Any(ur => ur.Role.Name == "DepartmentAdmin"), cancellationToken);
                if (existingDeptAdmin)
                {
                    return Result<UserDto>.Failure($"Phòng ban '{department.Name}' hiện đã có Trưởng phòng quản lý. Mỗi phòng ban chỉ được bổ nhiệm một Trưởng phòng.");
                }

                // 4.2. Không ghi đè Quota phòng ban (đã do AllocateDepartmentStorageQuotaCommand quản lý riêng).
                // Nếu có yêu cầu cấp quota cá nhân ban đầu cho Trưởng phòng, kiểm tra trần Quota của chính phòng ban đó.
                if (request.StorageQuotaBytes.HasValue && request.StorageQuotaBytes.Value > 0)
                {
                    var usersAllocatedInDept = await _context.UserStorageQuotas
                        .Where(q => q.User.DepartmentId == department.Id)
                        .SumAsync(q => q.QuotaBytes, cancellationToken);

                    var availableInDept = Math.Max(0, department.StorageQuotaBytes - usersAllocatedInDept - department.SharedQuotaBytes);
                    if (request.StorageQuotaBytes.Value > availableInDept)
                    {
                        return Result<UserDto>.Failure(
                            $"Hạn mức cá nhân yêu cầu ({FormatBytes(request.StorageQuotaBytes.Value)}) vượt quá dung lượng khả dụng của phòng ban '{department.Name}' (Phòng còn trống: {FormatBytes(availableInDept)}).");
                    }

                    // Nếu chỉ định StorageProvider cụ thể: kiểm tra hạn mức còn trống của Provider đó trong phòng ban
                    if (request.StorageProviderId.HasValue)
                    {
                        var deptProviderAlloc = await _context.QuotaAllocations
                            .Where(a => a.OwnerKind == QuotaOwnerKind.Department && a.OwnerId == department.Id && a.StorageProviderId == request.StorageProviderId.Value)
                            .ToListAsync(cancellationToken);

                        var deptProviderAvail = deptProviderAlloc.Sum(a => Math.Max(0L, a.GrantedBytes - a.AllocatedToChildrenBytes));
                        if (request.StorageQuotaBytes.Value > deptProviderAvail)
                        {
                            return Result<UserDto>.Failure(
                                $"Hạn mức cá nhân yêu cầu ({FormatBytes(request.StorageQuotaBytes.Value)}) vượt quá dung lượng khả dụng của tài khoản lưu trữ đã chọn trong phòng ban '{department.Name}' (còn trống: {FormatBytes(deptProviderAvail)}).");
                        }
                    }

                    personalQuotaBytes = request.StorageQuotaBytes.Value;
                }
            }
            else
            {
                // 4.3. Mô hình Self-Setup (DepartmentId để trống theo EARS-03):
                // Cấp StorageQuotaBytes vào UserStorageQuota lấy từ dung lượng khả dụng của Tenant:
                // tenant.StorageQuotaBytes - (existingDeptsQuota + pendingAdminsQuota)
                var existingDeptsQuota = await _context.Departments
                    .Where(d => d.TenantId == tenant.Id)
                    .SumAsync(d => d.QuotaBytes, cancellationToken);

                var pendingAdminsQuota = await _context.UserStorageQuotas
                    .Where(q => q.User.TenantId == tenant.Id && q.User.DepartmentId == null)
                    .SumAsync(q => q.QuotaBytes, cancellationToken);

                var availableInTenant = Math.Max(0, tenant.StorageQuotaBytes - (existingDeptsQuota + pendingAdminsQuota));

                if (request.StorageQuotaBytes.HasValue && request.StorageQuotaBytes.Value > 0)
                {
                    if (request.StorageQuotaBytes.Value > availableInTenant)
                    {
                        return Result<UserDto>.Failure(
                            $"Hạn mức yêu cầu ({FormatBytes(request.StorageQuotaBytes.Value)}) vượt quá dung lượng khả dụng của Tổ chức (Tenant còn trống: {FormatBytes(availableInTenant)}).");
                    }

                    // Nếu chỉ định StorageProvider cụ thể: kiểm tra hạn mức khả dụng của Provider đó tại cấp Tenant
                    if (request.StorageProviderId.HasValue)
                    {
                        var tenantProviderAlloc = await _context.QuotaAllocations
                            .Where(a => a.OwnerKind == QuotaOwnerKind.Tenant && a.OwnerId == tenant.Id && a.StorageProviderId == request.StorageProviderId.Value)
                            .ToListAsync(cancellationToken);

                        var providerAvailable = tenantProviderAlloc.Sum(a => Math.Max(0L, a.GrantedBytes - a.AllocatedToChildrenBytes));
                        if (request.StorageQuotaBytes.Value > providerAvailable)
                        {
                            return Result<UserDto>.Failure(
                                $"Hạn mức yêu cầu ({FormatBytes(request.StorageQuotaBytes.Value)}) vượt quá dung lượng khả dụng của tài khoản lưu trữ đã chọn (còn trống: {FormatBytes(providerAvailable)}).");
                        }
                    }

                    personalQuotaBytes = request.StorageQuotaBytes.Value;
                }
                else
                {
                    // Khi không chỉ định cụ thể, mặc định cấp 0 byte (tránh vét sạch toàn bộ quota của Tenant)
                    personalQuotaBytes = 0L;
                }
            }

            // =========================================================================
            // BƯỚC 5: TÌM VAI TRÒ 'DepartmentAdmin' CỐ ĐỊNH TRONG HỆ THỐNG
            // =========================================================================
            var departmentAdminRole = await _context.Roles
                .FirstOrDefaultAsync(r => r.Name == "DepartmentAdmin", cancellationToken);

            if (departmentAdminRole == null)
            {
                return Result<UserDto>.Failure("Vai trò 'DepartmentAdmin' chưa được định nghĩa trong hệ thống.");
            }

            // =========================================================================
            // BƯỚC 6: KHỞI TẠO HOẶC TÁI KÍCH HOẠT TÀI KHOẢN TRƯỞNG PHÒNG (100% INVITATION-FIRST)
            // =========================================================================
            if (existingUser != null)
            {
                // Tái sử dụng danh tính (Reactivation): Giữ nguyên UserId cũ để đồng bộ 1-1 với Auth Service
                user = existingUser;
                user.FirstName = request.FirstName.Trim();
                user.LastName = request.LastName.Trim();
                user.PhoneNumber = string.IsNullOrWhiteSpace(request.PhoneNumber) ? null : request.PhoneNumber.Trim();
                user.TenantId = request.TenantId;
                user.Tenant = tenant;
                user.DepartmentId = department?.Id;
                user.Department = department;
                user.IsActive = true;
                user.EmailConfirmed = false;
                user.CreatedByUserId = _currentUserService.UserId;
                user.AuthorizationVersion = checked(user.AuthorizationVersion + 1);
                user.UpdatedAt = DateTime.UtcNow;
            }
            else
            {
                // All accounts go through invitation-first flow (spec §2: no self-registration).
                // IsActive=true so Auth can process acceptance; Ready=false in Auth prevents login until accepted.
                user = new User
                {
                    Id = Guid.NewGuid(),
                    Email = request.Email.Trim(),
                    FirstName = request.FirstName.Trim(),
                    LastName = request.LastName.Trim(),
                    PhoneNumber = string.IsNullOrWhiteSpace(request.PhoneNumber) ? null : request.PhoneNumber.Trim(),
                    TenantId = request.TenantId,
                    Tenant = tenant,
                    DepartmentId = department?.Id,
                    Department = department,
                    IsActive = true,
                    EmailConfirmed = false,
                    CreatedByUserId = _currentUserService.UserId
                };

                await _context.Users.AddAsync(user, cancellationToken);
            }

            // =========================================================================
            // BƯỚC 7: GÁN VAI TRÒ 'DepartmentAdmin' CHO NGƯỜI DÙNG
            // =========================================================================
            var hasDeptAdminRole = user.UserRoles.Any(ur => ur.RoleId == departmentAdminRole.Id);
            if (!hasDeptAdminRole)
            {
                var newUserRole = new UserRole
                {
                    Id = Guid.NewGuid(),
                    UserId = user.Id,
                    RoleId = departmentAdminRole.Id,
                    User = user,
                    Role = departmentAdminRole
                };
                user.UserRoles.Add(newUserRole);
                _context.UserRoles.Add(newUserRole);
            }

            // =========================================================================
            // BƯỚC 8: CẤP VÙNG NHỚ (QUOTA) TẠM THỜI CHO TRƯỞNG PHÒNG NẮM GIỮ
            // Bảng UserStorageQuota đóng vai trò là "ví giữ quota":
            // - Khi Trưởng phòng tự setup phòng ban, số quota này sẽ được chuyển thành Quota của phòng.
            // - Trưởng phòng sẽ tự chọn giữ lại một phần cho cá nhân, phần còn lại để chia cho nhân viên.
            // =========================================================================
            if (department != null && personalQuotaBytes > 0)
            {
                // Lưu User với DepartmentId trước để ResolveParentAsync tìm thấy phòng ban cha
                await _context.SaveChangesAsync(cancellationToken);

                // Cấp QuotaAllocation cho Trưởng phòng từ ngân sách phòng ban có sẵn (hỗ trợ lọc theo StorageProviderId nếu có)
                await _quotaAllocationService.GrantAsync(
                    QuotaOwnerKind.User,
                    user.Id,
                    personalQuotaBytes,
                    request.StorageProviderId,
                    cancellationToken);

                // T-31: ghi lịch sử cấp quota ban đầu
                await _context.QuotaHistories.AddAsync(new QuotaHistory
                {
                    Id = Guid.NewGuid(),
                    AccountId = user.Id,
                    QuotaRequestId = null,
                    EventType = Domain.Enums.QuotaHistoryEventType.InitialGrant,
                    OldQuotaBytes = 0,
                    NewQuotaBytes = personalQuotaBytes,
                    Note = $"Cấp quota ban đầu khi tạo tài khoản DepartmentAdmin cho phòng '{department.Name}'.",
                    OccurredAt = DateTime.UtcNow
                }, cancellationToken);
            }
            else
            {
                // Mô hình Self-Setup (chờ tự tạo phòng ban) hoặc Quota = 0: Lưu vào ví tạm UserStorageQuota
                var adminStorageQuota = await _context.UserStorageQuotas
                    .FirstOrDefaultAsync(q => q.UserId == user.Id && q.DepartmentId == (department != null ? department.Id : null), cancellationToken);

                if (adminStorageQuota == null)
                {
                    adminStorageQuota = new UserStorageQuota
                    {
                        Id = Guid.NewGuid(),
                        UserId = user.Id,
                        DepartmentId = department?.Id,
                        QuotaBytes = personalQuotaBytes,
                        UsedBytes = 0
                    };
                    await _context.UserStorageQuotas.AddAsync(adminStorageQuota, cancellationToken);
                }
                else
                {
                    adminStorageQuota.QuotaBytes = personalQuotaBytes;
                    adminStorageQuota.UsedBytes = 0;
                    adminStorageQuota.UpdatedAt = DateTime.UtcNow;
                }

                // T-31: ghi lịch sử cấp quota ban đầu (chỉ khi QuotaBytes > 0).
                if (adminStorageQuota.QuotaBytes > 0)
                {
                    await _context.QuotaHistories.AddAsync(new QuotaHistory
                    {
                        Id = Guid.NewGuid(),
                        AccountId = user.Id,
                        QuotaRequestId = null,
                        EventType = Domain.Enums.QuotaHistoryEventType.InitialGrant,
                        OldQuotaBytes = 0,
                        NewQuotaBytes = adminStorageQuota.QuotaBytes,
                        Note = $"Cấp quota ban đầu khi tạo tài khoản DepartmentAdmin bởi TenantAdmin '{_currentUserService.UserId}'.",
                        OccurredAt = DateTime.UtcNow
                    }, cancellationToken);
                }
            }

            // =========================================================================
            // BƯỚC 9: PHÁT LỜI MỜI QUA IInvitationIssuer (DMS không lưu token; Auth sở hữu)
            // =========================================================================
            tokenString = await _invitationIssuer.IssueAsync(user, "DepartmentAdminInvitation", TimeSpan.FromHours(48), cancellationToken);

            // =========================================================================
            // BƯỚC 10: GHI LỊCH SỬ KIỂM TOÁN (AUDIT LOG)
            // =========================================================================
            var auditLog = new AuditLog
            {
                Id = Guid.NewGuid(),
                TenantId = tenant.Id,
                UserId = user.Id,
                Action = "InviteDepartmentAdminWithQuota",
                EntityName = "User",
                EntityId = user.Id,
                Details = department != null
                    ? $"Mời Trưởng phòng '{user.FullName}' cho phòng '{department.Name}'. Hạn mức cá nhân: {FormatBytes(personalQuotaBytes)}."
                    : $"Mời Trưởng phòng '{user.FullName}' (chờ tự thiết lập phòng ban). Cấp ngân sách thiết lập: {FormatBytes(personalQuotaBytes)}.",
                CreatedAt = DateTime.UtcNow
            };
            _context.AuditLogs.Add(auditLog);

            // Lưu toàn bộ dữ liệu vào CSDL nội bộ & đồng bộ Scope lên Redis
            if (_coordinator != null)
            {
                var initiatedBy = _currentUserService.UserId ?? Guid.Empty;
                var scopeKey = department != null ? $"department:{department.Id}" : $"tenant:{tenant.Id}";
                var hashKey = ComputeHash256($"create-dept-admin:{user.Id:N}:{user.AuthorizationVersion}");
                try
                {
                    await _coordinator.ExecuteAsync(
                        new MutationRequest(scopeKey, hashKey, hashKey),
                        initiatedBy,
                        async ct =>
                        {
                            await _context.SaveChangesAsync(ct);
                        },
                        cancellationToken);
                }
                catch (DbUpdateException ex)
                {
                    if (ex.InnerException?.Message.Contains("IX_Users_Email", StringComparison.OrdinalIgnoreCase) == true
                        || ex.Message.Contains("IX_Users_Email", StringComparison.OrdinalIgnoreCase)
                        || ex.Message.Contains("Duplicate", StringComparison.OrdinalIgnoreCase))
                    {
                        return Result<UserDto>.Failure($"Email '{request.Email}' đã tồn tại trong hệ thống (xung đột dữ liệu đồng thời).");
                    }
                    throw;
                }
            }
            else
            {
                try
                {
                    await _context.SaveChangesAsync(cancellationToken);
                }
                catch (DbUpdateException ex)
                {
                    if (ex.InnerException?.Message.Contains("IX_Users_Email", StringComparison.OrdinalIgnoreCase) == true
                        || ex.Message.Contains("IX_Users_Email", StringComparison.OrdinalIgnoreCase)
                        || ex.Message.Contains("Duplicate", StringComparison.OrdinalIgnoreCase))
                    {
                        return Result<UserDto>.Failure($"Email '{request.Email}' đã tồn tại trong hệ thống (xung đột dữ liệu đồng thời).");
                    }
                    throw;
                }
            }
        }
        finally
        {
            // Giải phóng lock concurrency ngay khi CSDL đã lưu xong (không giữ lock khi gọi mail/provisioning)
            deptLock?.Release();
        }

        // =========================================================================
        // BƯỚC 11: TẠO FOLDER TRÊN CLOUD STORAGE (NGOÀI LOCK)
        // T-34: có phòng ban → tạo folder {tenant.Code}-{department.Code} trong folder Tenant, lưu vào
        // Department. Self-setup (department == null) → service bỏ qua; SetupDepartmentCommandHandler tạo sau.
        // Service không ném lỗi — lỗi provider chỉ đánh dấu ProvisioningState = Failed.
        // =========================================================================
        if (department != null)
        {
            await _folderProvisioning.ProvisionAsync(user.Id, cancellationToken);
        }

        // =========================================================================
        // BƯỚC 12: GỬI GMAIL MỜI TRƯỞNG PHÒNG KÍCH HOẠT TÀI KHOẢN (NGOÀI LOCK VÀ TRANSACTION)
        // =========================================================================
        try
        {
            await _emailService.SendDepartmentAdminInvitationAsync(
                toEmail: user.Email,
                recipientName: user.FullName,
                tenantName: tenant.Name,
                departmentName: department?.Name,
                token: tokenString,
                cancellationToken: cancellationToken);
        }
        catch (Exception ex)
        {
            // Không để lỗi SMTP làm đứt luồng tạo tài khoản
            // Token kích hoạt vẫn an toàn trong DB và user có thể nhận lại link
            _logger.LogWarning(ex, "Không thể gửi email kích hoạt tới '{Email}'. Token vẫn an toàn trong CSDL.", user.Email);
        }

        // =========================================================================
        // BƯỚC 13: TẢI LẠI ĐẦY ĐỦ QUAN HỆ NAVIGATION PROPERTIES ĐỂ TRẢ VỀ DTO (NGOÀI LOCK)
        // =========================================================================
        var createdUser = await _context.Users
            .AsNoTracking()
            .Include(u => u.Tenant)
            .Include(u => u.Department)
            .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
                    .ThenInclude(r => r.RolePermissions)
                        .ThenInclude(rp => rp.Permission)
            .FirstOrDefaultAsync(u => u.Id == user.Id, cancellationToken);

        return Result<UserDto>.Success(UserDto.FromEntity(createdUser ?? user));
    }

    private static string ComputeHash256(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
