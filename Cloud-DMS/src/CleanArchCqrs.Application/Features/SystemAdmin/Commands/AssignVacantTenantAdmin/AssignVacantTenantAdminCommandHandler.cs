using System.Security.Cryptography;
using System.Text;
using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Common.Services;
using CleanArchCqrs.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Application.Features.SystemAdmin.Commands.AssignVacantTenantAdmin;

/// <summary>
/// Xử lý nghiệp vụ mời Quản trị viên Doanh nghiệp Mới (TenantAdmin) cho Tenant đang khuyết Admin / tiếp quản lâm thời.
/// Tuân thủ nguyên tắc Zero File Transfer, Zero Quota Leakage và Zero Secret Policy.
/// </summary>
public sealed class AssignVacantTenantAdminCommandHandler : IRequestHandler<AssignVacantTenantAdminCommand, Result<AssignVacantTenantAdminResultDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly IEmailService _emailService;
    private readonly ILogger<AssignVacantTenantAdminCommandHandler> _logger;
    private readonly IInvitationIssuer _invitationIssuer;
    private readonly IAuthorizationMutationCoordinator? _coordinator;

    public AssignVacantTenantAdminCommandHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        IEmailService emailService,
        ILogger<AssignVacantTenantAdminCommandHandler> logger,
        IInvitationIssuer? invitationIssuer = null,
        IAuthorizationMutationCoordinator? coordinator = null)
    {
        _context = context;
        _currentUserService = currentUserService;
        _emailService = emailService;
        _logger = logger;
        _invitationIssuer = invitationIssuer ?? new NoOpInvitationIssuer();
        _coordinator = coordinator;
    }

    public async Task<Result<AssignVacantTenantAdminResultDto>> Handle(AssignVacantTenantAdminCommand request, CancellationToken cancellationToken)
    {
        // 1. Kiểm tra thẩm quyền SystemAdmin của người gọi
        if (_currentUserService.Role != "SystemAdmin")
        {
            return Result<AssignVacantTenantAdminResultDto>.Failure(
                "Chỉ Quản trị viên Toàn hệ thống (SystemAdmin) mới có quyền mời Quản trị viên Doanh nghiệp mới.");
        }

        // 2. Tra cứu Tenant
        var tenant = await _context.Tenants
            .Include(t => t.Users)
            .FirstOrDefaultAsync(t => t.Id == request.TenantId, cancellationToken);

        if (tenant == null)
        {
            return Result<AssignVacantTenantAdminResultDto>.Failure(
                "Không tìm thấy tổ chức với ID đã cung cấp.");
        }

        // 3. Kiểm tra xem Tenant có đang khuyết Admin hoặc tiếp quản lâm thời không
        var hasActiveAdmin = await _context.Users
            .AnyAsync(u => u.TenantId == tenant.Id && u.IsActive && u.UserRoles.Any(r => r.Role.Name == "TenantAdmin"), cancellationToken);

        if (!tenant.IsInterimManaged && hasActiveAdmin)
        {
            return Result<AssignVacantTenantAdminResultDto>.Failure(
                "Tổ chức này hiện đã có Quản trị viên đang hoạt động bình thường. Vui lòng thực hiện vô hiệu hóa (Offboard) trước nếu muốn thay thế.");
        }

        // 4. Kiểm tra Email người mới
        var normalizedEmail = request.Email.Trim().ToLowerInvariant();
        var existingUser = await _context.Users
            .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(u => u.Email.ToLower() == normalizedEmail, cancellationToken);

        if (existingUser != null && existingUser.IsActive)
        {
            return Result<AssignVacantTenantAdminResultDto>.Failure(
                $"Email '{request.Email}' đã được sử dụng bởi một tài khoản đang hoạt động trong hệ thống. Vui lòng sử dụng email khác.");
        }

        // 5. Tra cứu Role TenantAdmin
        var tenantAdminRole = await _context.Roles
            .FirstOrDefaultAsync(r => r.Name == "TenantAdmin", cancellationToken);

        if (tenantAdminRole == null)
        {
            return Result<AssignVacantTenantAdminResultDto>.Failure(
                "Không tìm thấy vai trò 'TenantAdmin' trong hệ thống.");
        }

        // 6. Khởi tạo hoặc Tái sử dụng User theo nguyên tắc Account Identity Preservation
        User targetUser;
        if (existingUser != null)
        {
            targetUser = existingUser;
            targetUser.TenantId = tenant.Id;
            targetUser.DepartmentId = null;
            targetUser.FirstName = request.FirstName.Trim();
            targetUser.LastName = request.LastName.Trim();
            if (!string.IsNullOrWhiteSpace(request.PhoneNumber))
            {
                targetUser.PhoneNumber = request.PhoneNumber.Trim();
            }
            targetUser.IsActive = false; // Chờ kích hoạt
            targetUser.EmailConfirmed = false;
            targetUser.AuthorizationVersion++;

            if (!targetUser.UserRoles.Any(ur => ur.RoleId == tenantAdminRole.Id))
            {
                var newUserRole = new UserRole(Guid.NewGuid(), targetUser.Id, tenantAdminRole.Id);
                await _context.UserRoles.AddAsync(newUserRole, cancellationToken);
            }
        }
        else
        {
            targetUser = new User(
                tenantId: tenant.Id,
                departmentId: null,
                email: normalizedEmail,
                firstName: request.FirstName.Trim(),
                lastName: request.LastName.Trim(),
                phoneNumber: request.PhoneNumber?.Trim()
            )
            {
                IsActive = true,
                EmailConfirmed = false,
                AuthorizationVersion = 1,
                CreatedByUserId = _currentUserService.UserId
            };
            targetUser.UserRoles.Add(new UserRole(Guid.NewGuid(), targetUser.Id, tenantAdminRole.Id));
            await _context.Users.AddAsync(targetUser, cancellationToken);
        }

        // 7 & 8. Phát hành token lời mời qua IInvitationIssuer (DMS không lưu token; Auth sở hữu)
        var tokenValue = await _invitationIssuer.IssueAsync(targetUser, "TenantAdminInvitation", TimeSpan.FromHours(48), cancellationToken);
        var expiresAt = DateTime.UtcNow.AddHours(48);

        // 9. Ghi AuditLog
        var auditLog = new AuditLog
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            UserId = _currentUserService.UserId,
            Action = "INVITE_VACANT_TENANT_ADMIN",
            EntityName = "Tenant",
            EntityId = tenant.Id,
            Details = $"Phát hành lời mời Quản trị viên mới cho email {normalizedEmail} (Họ tên: {targetUser.FullName}). Thời hạn kích hoạt: 48 giờ. Ghi chú: {request.Note ?? "N/A"}",
            CreatedAt = DateTime.UtcNow
        };
        await _context.AuditLogs.AddAsync(auditLog, cancellationToken);

        // 10. Commit Database Transaction & Sync Scope to Redis
        if (_coordinator != null)
        {
            var initiatedBy = _currentUserService.UserId ?? Guid.Empty;
            var scopeKey = $"tenant:{tenant.Id}";
            var hashKey = ComputeHash256($"invite-tenant-admin:{targetUser.Id:N}:{targetUser.AuthorizationVersion}");
            await _coordinator.ExecuteAsync(
                new MutationRequest(scopeKey, hashKey, hashKey),
                initiatedBy,
                _ => Task.CompletedTask,
                cancellationToken);
        }
        else
        {
            await _context.SaveChangesAsync(cancellationToken);
        }

        // 11. Gửi Gmail bất đồng bộ ngoài transaction
        try
        {
            await _emailService.SendTenantAdminInvitationAsync(
                toEmail: targetUser.Email,
                recipientName: targetUser.FullName,
                tenantName: tenant.Name,
                token: tokenValue,
                cancellationToken: cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Không thể gửi email kích hoạt tới {Email}. SystemAdmin có thể bấm nút 'Gửi lại lời mời' sau.", targetUser.Email);
        }

        return Result<AssignVacantTenantAdminResultDto>.Success(new AssignVacantTenantAdminResultDto(
            tenant.Id,
            tenant.Code,
            targetUser.Id,
            targetUser.Email,
            targetUser.FullName,
            "InvitationSent",
            expiresAt,
            "Đã phát hành lời mời thành công. Thư kích hoạt có thời hạn 48 giờ đã được gửi tới email của Quản trị viên mới."
        ));
    }

    private static string ComputeHash256(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
