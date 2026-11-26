using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Common.Services;
using CleanArchCqrs.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Security.Cryptography;
using System.Text;

namespace CleanArchCqrs.Application.Features.SystemAdmin.Commands.ResendVacantTenantAdminInvitation;

/// <summary>
/// Handler xử lý gửi lại thư mời kích hoạt Quản trị viên mới cho Tenant đang khuyết Admin.
/// </summary>
public sealed class ResendVacantTenantAdminInvitationCommandHandler : IRequestHandler<ResendVacantTenantAdminInvitationCommand, Result<ResendVacantTenantAdminInvitationResultDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly IEmailService _emailService;
    private readonly ILogger<ResendVacantTenantAdminInvitationCommandHandler> _logger;
    private readonly IInvitationIssuer _invitationIssuer;
    private readonly IAuthorizationMutationCoordinator? _coordinator;

    public ResendVacantTenantAdminInvitationCommandHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        IEmailService emailService,
        ILogger<ResendVacantTenantAdminInvitationCommandHandler> logger,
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

    public async Task<Result<ResendVacantTenantAdminInvitationResultDto>> Handle(ResendVacantTenantAdminInvitationCommand request, CancellationToken cancellationToken)
    {
        if (_currentUserService.Role != "SystemAdmin")
        {
            return Result<ResendVacantTenantAdminInvitationResultDto>.Failure(
                "Chỉ Quản trị viên Toàn hệ thống (SystemAdmin) mới có quyền gửi lại lời mời.");
        }

        var tenant = await _context.Tenants
            .FirstOrDefaultAsync(t => t.Id == request.TenantId, cancellationToken);

        if (tenant == null)
        {
            return Result<ResendVacantTenantAdminInvitationResultDto>.Failure(
                "Không tìm thấy tổ chức với ID đã cung cấp.");
        }

        // Tìm User TenantAdmin pending gần nhất của Tenant này
        var pendingUser = await _context.Users
            .Where(u => u.TenantId == tenant.Id &&
                        !u.EmailConfirmed &&
                        u.UserRoles.Any(r => r.Role.Name == "TenantAdmin"))
            .OrderByDescending(u => u.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        if (pendingUser == null)
        {
            return Result<ResendVacantTenantAdminInvitationResultDto>.Failure(
                "Không tìm thấy lời mời Quản trị viên nào đang chờ xử lý của tổ chức này.");
        }

        // Sinh token an toàn mới qua IInvitationIssuer (hạn 48 giờ)
        var newTokenValue = await _invitationIssuer.IssueAsync(pendingUser, "TenantAdminInvitation", TimeSpan.FromHours(48), cancellationToken);
        var expiresAt = DateTime.UtcNow.AddHours(48);

        // Ghi AuditLog
        var auditLog = new AuditLog
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            UserId = _currentUserService.UserId,
            Action = "RESEND_VACANT_TENANT_ADMIN_INVITATION",
            EntityName = "Tenant",
            EntityId = tenant.Id,
            Details = $"Gửi lại thư mời kích hoạt Quản trị viên mới tới email {pendingUser.Email}. Thời hạn mới: 48 giờ.",
            CreatedAt = DateTime.UtcNow
        };
        await _context.AuditLogs.AddAsync(auditLog, cancellationToken);

        await _context.SaveChangesAsync(cancellationToken);

        // Đồng bộ Scope Tenant lên Redis
        if (_coordinator != null)
        {
            var tenantScopeKey = $"tenant:{tenant.Id}";
            var tenantHashKey = ComputeHash256($"resend-tenant-admin:{pendingUser.Id:N}:{pendingUser.AuthorizationVersion}");
            await _coordinator.ExecuteAsync(
                new MutationRequest(tenantScopeKey, tenantHashKey, tenantHashKey),
                _currentUserService.UserId ?? Guid.Empty,
                _ => Task.CompletedTask,
                cancellationToken);
        }

        // Gửi Gmail async ngoài transaction (chỉ gửi gmail sau khi log đã được lưu vào hệ thống)
        try
        {
            await _emailService.SendTenantAdminInvitationAsync(
                toEmail: pendingUser.Email,
                recipientName: pendingUser.FullName,
                tenantName: tenant.Name,
                token: newTokenValue,
                cancellationToken: cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Không thể gửi lại email kích hoạt tới {Email}.", pendingUser.Email);
        }

        return Result<ResendVacantTenantAdminInvitationResultDto>.Success(new ResendVacantTenantAdminInvitationResultDto(
            tenant.Id,
            pendingUser.Email,
            "InvitationResent",
            expiresAt,
            "Đã gửi lại thư mời kích hoạt thành công. Token mới có hiệu lực trong 48 giờ tiếp theo."
        ));
    }

    private static string ComputeHash256(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}

