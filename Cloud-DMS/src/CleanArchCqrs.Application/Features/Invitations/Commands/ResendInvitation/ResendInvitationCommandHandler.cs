using System.Security.Cryptography;
using System.Text;
using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Common.Services;
using CleanArchCqrs.Application.Features.Invitations.Common;
using CleanArchCqrs.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Application.Features.Invitations.Commands.ResendInvitation;

public sealed class ResendInvitationCommandHandler : IRequestHandler<ResendInvitationCommand, Result<ResendInvitationResultDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly IEmailService _emailService;
    private readonly ILogger<ResendInvitationCommandHandler> _logger;
    private readonly IInvitationIssuer _invitationIssuer;
    private readonly IAuthorizationMutationCoordinator? _coordinator;

    public ResendInvitationCommandHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        IEmailService emailService,
        ILogger<ResendInvitationCommandHandler> logger,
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

    /// <summary>
    /// @ears .sdd/features/user-lifecycle/invitation-lifecycle/SPEC.md#corrective-requirements--inv-resend-sync-1-2026-11-21
    /// REQ-RS-001..004: commit resend state through the authorization coordinator before emailing.
    /// </summary>
    public async Task<Result<ResendInvitationResultDto>> Handle(ResendInvitationCommand request, CancellationToken cancellationToken)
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
            return Result<ResendInvitationResultDto>.Failure("Không tìm thấy thông tin tài khoản được mời.");
        }

        // 2. EARS-08: Chặn tài khoản đã Active
        if (targetUser.EmailConfirmed && targetUser.IsActive)
        {
            return Result<ResendInvitationResultDto>.Failure("Tài khoản này đã được kích hoạt thành công, không thể gửi lại lời mời.");
        }

        // 3. EARS-01 -> EARS-05, EARS-07A/B/C: Scope Guard Validation
        var targetRole = targetUser.UserRoles.Select(ur => ur.Role.Name).FirstOrDefault() ?? "Employee";
        var scopeResult = InvitationScopeGuard.ValidateScope(_currentUserService, targetUser, targetRole);
        if (scopeResult.IsFailure)
        {
            return Result<ResendInvitationResultDto>.Failure(scopeResult.Error!);
        }

        // 4. EARS-09: Kiểm tra Rate Limit 120 giây giữa 2 lần gửi lại
        var lastResendAudit = await _context.AuditLogs
            .Where(a => a.EntityId == targetUser.Id &&
                        a.Action == "RESEND_INVITATION")
            .OrderByDescending(a => a.CreatedAt)
            .Select(a => (DateTime?)a.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        var lastSent = lastResendAudit ?? targetUser.CreatedAt;
        var elapsedSeconds = (DateTime.UtcNow - lastSent).TotalSeconds;
        if (elapsedSeconds < 120)
        {
            return Result<ResendInvitationResultDto>.Failure("Vui lòng đợi ít nhất 2 phút trước khi gửi lại lời mời cho email này.");
        }

        // 5. EARS-10: Cấp mã token bảo mật mới thời hạn 48 giờ
        var invitationType = targetRole switch
        {
            "TenantAdmin" => "TenantAdminInvitation",
            "DepartmentAdmin" => "DepartmentAdminInvitation",
            _ => "EmployeeInvitation"
        };

        // Identity provisioning and authorization publication must describe the same user version.
        // A successful direct-save fallback would recreate the stale Redis projection defect.
        var initiatedBy = _currentUserService.UserId ?? Guid.Empty;
        if (_coordinator is null || initiatedBy == Guid.Empty)
        {
            throw new SecurityUnavailableException();
        }

        var nextVersion = checked(targetUser.AuthorizationVersion + 1);
        var scopeKey = targetUser.TenantId.HasValue ? $"tenant:{targetUser.TenantId}" : "global";
        var hashKey = ComputeHash256($"resend-invitation:{targetUser.Id:N}:{nextVersion}");
        var newExpiresAt = DateTime.UtcNow.AddHours(48);
        string? rawToken = null;

        await _coordinator.ExecuteAsync(
            new MutationRequest(scopeKey, hashKey, hashKey),
            initiatedBy,
            async ct =>
            {
                targetUser.AuthorizationVersion = nextVersion;
                rawToken = await _invitationIssuer.IssueAsync(targetUser, invitationType, TimeSpan.FromHours(48), ct);

                await _context.AuditLogs.AddAsync(new AuditLog
                {
                    Id = Guid.NewGuid(),
                    TenantId = targetUser.TenantId,
                    UserId = initiatedBy,
                    Action = "RESEND_INVITATION",
                    EntityName = "User",
                    EntityId = targetUser.Id,
                    Details = $"Gửi lại thư mời kích hoạt tài khoản {targetUser.Email} (Vai trò: {targetRole}). Thời hạn mới: 48 giờ.",
                    CreatedAt = DateTime.UtcNow
                }, ct);
                // The coordinator commits these changes together with its authorization outbox.
                // Do not call SaveChangesAsync here or before entering the coordinator.
            },
            cancellationToken);

        // A concurrent/idempotent request may receive an existing receipt without running
        // this callback. It has no newly issued token to email and must not claim success.
        if (string.IsNullOrWhiteSpace(rawToken))
        {
            throw new AuthorizationMutationPendingException();
        }

        // 8. EARS-11: Gửi email bất đồng bộ qua Gmail (không làm gián đoạn transaction nếu lỗi SMTP)
        try
        {
            if (targetRole == "TenantAdmin")
            {
                await _emailService.SendTenantAdminInvitationAsync(
                    toEmail: targetUser.Email,
                    recipientName: targetUser.FullName,
                    tenantName: targetUser.Tenant?.Name ?? "Tổ chức",
                    token: rawToken,
                    cancellationToken: cancellationToken);
            }
            else if (targetRole == "DepartmentAdmin")
            {
                await _emailService.SendDepartmentAdminInvitationAsync(
                    toEmail: targetUser.Email,
                    recipientName: targetUser.FullName,
                    tenantName: targetUser.Tenant?.Name ?? "Tổ chức",
                    departmentName: targetUser.Department?.Name,
                    token: rawToken,
                    cancellationToken: cancellationToken);
            }
            else
            {
                await _emailService.SendUserActivationEmailAsync(
                    toEmail: targetUser.Email,
                    recipientName: targetUser.FullName,
                    token: rawToken,
                    cancellationToken: cancellationToken);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Invitation email delivery failed ({ErrorType}).", ex.GetType().Name);
        }

        return Result<ResendInvitationResultDto>.Success(new ResendInvitationResultDto(
            targetUser.Id,
            targetUser.Email,
            newExpiresAt,
            "Đã gửi lại thư mời kích hoạt thành công. Token mới có hiệu lực trong 48 giờ tiếp theo."
        ));
    }

    private static string ComputeHash256(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
