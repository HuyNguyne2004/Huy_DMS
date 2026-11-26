using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Application.Features.SystemAdmin.Commands.CancelVacantTenantAdminInvitation;

/// <summary>
/// Handler xử lý hủy lời mời Quản trị viên mới đang chờ xử lý của Tenant.
/// Tích hợp cơ chế Dọn dẹp Thông minh (Smart Cleanup): Xóa hẳn tài khoản nếu gửi nhầm người ngoài.
/// </summary>
public sealed class CancelVacantTenantAdminInvitationCommandHandler : IRequestHandler<CancelVacantTenantAdminInvitationCommand, Result<CancelVacantTenantAdminInvitationResultDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly ILogger<CancelVacantTenantAdminInvitationCommandHandler> _logger;
    private readonly IAuthIdentityClient? _authIdentityClient;

    public CancelVacantTenantAdminInvitationCommandHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        ILogger<CancelVacantTenantAdminInvitationCommandHandler> logger,
        IAuthIdentityClient? authIdentityClient = null)
    {
        _context = context;
        _currentUserService = currentUserService;
        _logger = logger;
        _authIdentityClient = authIdentityClient;
    }

    public async Task<Result<CancelVacantTenantAdminInvitationResultDto>> Handle(CancelVacantTenantAdminInvitationCommand request, CancellationToken cancellationToken)
    {
        if (_currentUserService.Role != "SystemAdmin")
        {
            return Result<CancelVacantTenantAdminInvitationResultDto>.Failure(
                "Chỉ Quản trị viên Toàn hệ thống (SystemAdmin) mới có quyền hủy lời mời.");
        }

        var tenant = await _context.Tenants
            .FirstOrDefaultAsync(t => t.Id == request.TenantId, cancellationToken);

        if (tenant == null)
        {
            return Result<CancelVacantTenantAdminInvitationResultDto>.Failure(
                "Không tìm thấy tổ chức với ID đã cung cấp.");
        }

        // Tìm User TenantAdmin pending của Tenant này
        var pendingUser = await _context.Users
            .Where(u => u.TenantId == tenant.Id &&
                        (!u.EmailConfirmed || !u.IsActive) &&
                        u.UserRoles.Any(r => r.Role.Name == "TenantAdmin"))
            .OrderByDescending(u => u.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        if (pendingUser == null)
        {
            return Result<CancelVacantTenantAdminInvitationResultDto>.Failure(
                "Không tìm thấy lời mời Quản trị viên nào đang chờ xử lý của tổ chức này.");
        }

        var user = pendingUser;
        var userEmail = user.Email;

        // Cơ chế Dọn dẹp Thông minh (Smart Cleanup):
        // Nếu là tài khoản mới toanh do gửi nhầm cho người ngoài (chưa từng đăng nhập, chưa confirm email)
        // DMS không bao giờ ghi EmailConfirmed/LastLoginAt, nên hai cờ này không phân biệt được tài khoản
        // đang dùng thật. Auth là nguồn sự thật; không hỏi được thì coi như không biết và không xóa.
        bool? activated = null;
        if (_authIdentityClient is not null)
        {
            try
            {
                activated = await _authIdentityClient.IsActivatedAsync(user.Id, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Không xác định được trạng thái kích hoạt của {UserId}; giữ lại tài khoản.", user.Id);
            }
        }

        // Các FK này là RESTRICT/NO ACTION: còn tham chiếu thì CSDL từ chối DELETE (lỗi 1451) → HTTP 500.
        var hasRetainedRecords =
            await _context.Folders.AnyAsync(x => x.OwnerId == user.Id, cancellationToken)
            || await _context.QuotaHistories.AnyAsync(x => x.AccountId == user.Id, cancellationToken)
            || await _context.QuotaGrants.AnyAsync(x => x.AccountId == user.Id, cancellationToken)
            || await _context.QuotaRequests.AnyAsync(
                x => x.RequesterId == user.Id || x.ApproverId == user.Id || x.DecidedByUserId == user.Id, cancellationToken)
            || await _context.QuotaReservations.AnyAsync(x => x.UserId == user.Id, cancellationToken)
            || await _context.FileUploadSessions.AnyAsync(x => x.UserId == user.Id, cancellationToken)
            || await _context.Notifications.AnyAsync(x => x.RecipientUserId == user.Id, cancellationToken)
            || await _context.TeamMembers.AnyAsync(x => x.UserId == user.Id, cancellationToken)
            || await _context.DelegationAssignments.AnyAsync(
                x => x.DelegatorUserId == user.Id || x.TargetUserId == user.Id, cancellationToken)
            || await _context.AuditLogs.AnyAsync(x => x.UserId == user.Id, cancellationToken)
            || await _context.Users.AnyAsync(x => x.CreatedByUserId == user.Id, cancellationToken);

        var neverActivatedConfirmed = _authIdentityClient is null || activated == false;

        bool isAccidentalExternalUser = !user.EmailConfirmed && user.LastLoginAt == null
            && !hasRetainedRecords && neverActivatedConfirmed;

        if (isAccidentalExternalUser)
        {
            // Xóa sạch role, quota và tài khoản User để CSDL sạch sẽ 100%
            var userRoles = await _context.UserRoles
                .Where(ur => ur.UserId == user.Id)
                .ToListAsync(cancellationToken);
            _context.UserRoles.RemoveRange(userRoles);

            var quotas = await _context.UserStorageQuotas
                .Where(q => q.UserId == user.Id)
                .ToListAsync(cancellationToken);
            _context.UserStorageQuotas.RemoveRange(quotas);

            _context.Users.Remove(user);
        }
        else
        {
            // Tài khoản cựu nhân sự cũ: giữ nguyên hồ sơ, chỉ tách TenantId
            user.TenantId = null;
            user.IsActive = false;
        }

        // Ghi AuditLog
        var auditLog = new AuditLog
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            UserId = _currentUserService.UserId,
            Action = "CANCEL_VACANT_TENANT_ADMIN_INVITATION",
            EntityName = "Tenant",
            EntityId = tenant.Id,
            Details = $"Hủy lời mời Quản trị viên mới gửi cho email {userEmail}." + (isAccidentalExternalUser ? " (Đã dọn sạch tài khoản tạm khỏi CSDL)." : " (Đã gỡ liên kết Tenant khỏi cựu nhân sự)."),
            CreatedAt = DateTime.UtcNow
        };
        await _context.AuditLogs.AddAsync(auditLog, cancellationToken);

        await _context.SaveChangesAsync(cancellationToken);

        return Result<CancelVacantTenantAdminInvitationResultDto>.Success(new CancelVacantTenantAdminInvitationResultDto(
            tenant.Id,
            "Đã hủy lời mời đang chờ thành công và dọn sạch dữ liệu tạm. Bạn có thể phát hành lời mời cho Quản trị viên khác."
        ));
    }
}

