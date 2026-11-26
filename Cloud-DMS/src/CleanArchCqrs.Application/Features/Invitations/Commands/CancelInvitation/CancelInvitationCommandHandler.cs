using System.Security.Cryptography;
using System.Text;
using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Invitations.Common;
using CleanArchCqrs.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Application.Features.Invitations.Commands.CancelInvitation;

public sealed class CancelInvitationCommandHandler : IRequestHandler<CancelInvitationCommand, Result<CancelInvitationResultDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly ILogger<CancelInvitationCommandHandler> _logger;
    private readonly IAuthorizationMutationCoordinator? _coordinator;
    private readonly IAuthIdentityClient? _authIdentityClient;

    public CancelInvitationCommandHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        ILogger<CancelInvitationCommandHandler> logger,
        IAuthorizationMutationCoordinator? coordinator = null,
        IAuthIdentityClient? authIdentityClient = null)
    {
        _context = context;
        _currentUserService = currentUserService;
        _logger = logger;
        _coordinator = coordinator;
        _authIdentityClient = authIdentityClient;
    }

    public async Task<Result<CancelInvitationResultDto>> Handle(CancelInvitationCommand request, CancellationToken cancellationToken)
    {
        // 1. EARS-06: Tìm người dùng mục tiêu
        var targetUser = await _context.Users
            .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
            .Include(u => u.Tenant)
            .Include(u => u.Department)
            .FirstOrDefaultAsync(u => u.Id == request.TargetUserId, cancellationToken);

        if (targetUser == null)
        {
            return Result<CancelInvitationResultDto>.Failure("Không tìm thấy thông tin tài khoản được mời.");
        }

        // 2. EARS-14: Chặn tài khoản đã Active
        if (targetUser.EmailConfirmed && targetUser.IsActive)
        {
            return Result<CancelInvitationResultDto>.Failure(
                "Tài khoản đã kích hoạt, không thể hủy lời mời. Vui lòng sử dụng quy trình thôi việc/vô hiệu hóa nhân sự (Offboard).");
        }

        // 3. EARS-13A-E: Scope Guard Validation
        var targetRole = targetUser.UserRoles.Select(ur => ur.Role.Name).FirstOrDefault() ?? "Employee";
        var scopeResult = InvitationScopeGuard.ValidateScope(_currentUserService, targetUser, targetRole);
        if (scopeResult.IsFailure)
        {
            return Result<CancelInvitationResultDto>.Failure(scopeResult.Error!);
        }

        var userEmail = targetUser.Email;
        var tenantId = targetUser.TenantId;
        var userId = targetUser.Id;
        var authVersion = targetUser.AuthorizationVersion;

        // 4. EARS-16 & EARS-17: Smart Cleanup Engine
        // Nếu là người ngoài gửi nhầm (chưa từng đăng nhập, chưa xác nhận email) -> Hard Delete
        // DMS không bao giờ ghi EmailConfirmed/LastLoginAt (Auth giữ trạng thái đăng nhập), nên guard
        // EARS-14 ở bước 2 không khớp với bất kỳ tài khoản thật nào. Auth là nguồn sự thật duy nhất.
        bool? activated = null;
        if (_authIdentityClient is not null)
        {
            try
            {
                activated = await _authIdentityClient.IsActivatedAsync(userId, cancellationToken);
            }
            catch (Exception ex)
            {
                // Không suy ra "chưa kích hoạt" từ một lượt tra cứu thất bại: hậu quả là xóa vĩnh viễn.
                _logger.LogWarning(ex, "Không xác định được trạng thái kích hoạt của {UserId}; giữ lại tài khoản.", userId);
            }
        }

        if (activated == true)
        {
            return Result<CancelInvitationResultDto>.Failure(
                "Tài khoản đã kích hoạt, không thể hủy lời mời. Vui lòng sử dụng quy trình thôi việc/vô hiệu hóa nhân sự (Offboard).");
        }

        // Các FK dưới đây là RESTRICT/NO ACTION: còn tham chiếu thì CSDL từ chối DELETE (lỗi 1451)
        // và handler không bắt exception → HTTP 500. Tài khoản đã để lại bản ghi cũng không còn là
        // "gửi nhầm cho người ngoài" nữa, nên đi nhánh gỡ liên kết để giữ nguyên dữ liệu.
        var hasRetainedRecords =
            await _context.Folders.AnyAsync(x => x.OwnerId == userId, cancellationToken)
            || await _context.QuotaHistories.AnyAsync(x => x.AccountId == userId, cancellationToken)
            || await _context.QuotaGrants.AnyAsync(x => x.AccountId == userId, cancellationToken)
            || await _context.QuotaRequests.AnyAsync(
                x => x.RequesterId == userId || x.ApproverId == userId || x.DecidedByUserId == userId, cancellationToken)
            || await _context.QuotaReservations.AnyAsync(x => x.UserId == userId, cancellationToken)
            || await _context.FileUploadSessions.AnyAsync(x => x.UserId == userId, cancellationToken)
            || await _context.Notifications.AnyAsync(x => x.RecipientUserId == userId, cancellationToken)
            || await _context.TeamMembers.AnyAsync(x => x.UserId == userId, cancellationToken)
            || await _context.DelegationAssignments.AnyAsync(
                x => x.DelegatorUserId == userId || x.TargetUserId == userId, cancellationToken)
            || await _context.AuditLogs.AnyAsync(x => x.UserId == userId, cancellationToken)
            || await _context.Users.AnyAsync(x => x.CreatedByUserId == userId, cancellationToken);

        // Chưa hỏi được Auth thì coi như không biết, và không biết thì không xóa.
        var neverActivatedConfirmed = _authIdentityClient is null || activated == false;

        bool isAccidentalExternalUser = !targetUser.EmailConfirmed && targetUser.LastLoginAt == null
            && !hasRetainedRecords && neverActivatedConfirmed;
        string cleanupAction;
        string message;

        if (isAccidentalExternalUser)
        {
            cleanupAction = "HARD_DELETED";
            message = $"Đã hủy lời mời và xóa sạch tài khoản {userEmail} khỏi hệ thống.";

            // Xóa gán vai trò
            var userRoles = await _context.UserRoles
                .Where(ur => ur.UserId == targetUser.Id)
                .ToListAsync(cancellationToken);
            _context.UserRoles.RemoveRange(userRoles);

            // Xóa ví hạn mức UserStorageQuota (tự động hoàn trả dung lượng về quỹ chung)
            var quotas = await _context.UserStorageQuotas
                .Where(q => q.UserId == targetUser.Id)
                .ToListAsync(cancellationToken);
            _context.UserStorageQuotas.RemoveRange(quotas);

            // ExternalFolders.NodeId là khóa đa hình nên CSDL không chặn; bỏ sót sẽ còn hàng mồ côi
            // trỏ tới thư mục Drive của một tài khoản không còn tồn tại.
            var folderMappings = await _context.ExternalFolders
                .Where(f => f.NodeId == targetUser.Id)
                .ToListAsync(cancellationToken);
            _context.ExternalFolders.RemoveRange(folderMappings);

            // Xóa cứng bản ghi User
            _context.Users.Remove(targetUser);
        }
        else
        {
            // Cựu nhân sự cũ: Bảo toàn danh tính, chỉ gỡ liên kết tổ chức & phòng ban
            cleanupAction = "UNLINKED_FORMER_EMPLOYEE";
            message = $"Đã hủy lời mời và gỡ liên kết tổ chức/phòng ban của nhân sự {userEmail}.";

            targetUser.TenantId = null;
            targetUser.DepartmentId = null;
            targetUser.IsActive = false;
        }

        // 5. EARS-18: Ghi AuditLog
        var auditLog = new AuditLog
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            UserId = _currentUserService.UserId,
            Action = "CANCEL_INVITATION",
            EntityName = "User",
            EntityId = userId,
            Details = $"Hủy lời mời người dùng {userEmail} (Phương thức dọn dẹp: {cleanupAction}).",
            CreatedAt = DateTime.UtcNow
        };
        await _context.AuditLogs.AddAsync(auditLog, cancellationToken);

        // 6. Lưu thay đổi DB
        await _context.SaveChangesAsync(cancellationToken);

        return Result<CancelInvitationResultDto>.Success(new CancelInvitationResultDto(
            userId,
            userEmail,
            cleanupAction,
            message
        ));
    }

    private static string ComputeHash256(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
