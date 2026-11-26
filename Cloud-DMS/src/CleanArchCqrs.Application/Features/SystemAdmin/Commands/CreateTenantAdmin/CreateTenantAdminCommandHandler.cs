using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Common.Services;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Application.Features.SystemAdmin.DTOs;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace CleanArchCqrs.Application.Features.SystemAdmin.Commands.CreateTenantAdmin;

public class CreateTenantAdminCommandHandler : IRequestHandler<CreateTenantAdminCommand, Result<UserDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly IEmailService _emailService;
    private readonly ICurrentUserService _currentUserService;
    private readonly IAccountFolderProvisioningService _folderProvisioning;
    private readonly IQuotaAllocationService _quotaAllocationService;
    private readonly IIdentitySync _identitySync;
    private readonly IInvitationIssuer _invitationIssuer;
    private readonly IAuthorizationMutationCoordinator? _coordinator;

    public CreateTenantAdminCommandHandler(
        IApplicationDbContext context,
        IEmailService emailService,
        ICurrentUserService currentUserService,
        IAccountFolderProvisioningService folderProvisioning,
        IQuotaAllocationService quotaAllocationService,
        IIdentitySync? identitySync = null,
        IInvitationIssuer? invitationIssuer = null,
        IAuthorizationMutationCoordinator? coordinator = null)
    {
        _context = context;
        _emailService = emailService;
        _currentUserService = currentUserService;
        _folderProvisioning = folderProvisioning;
        _quotaAllocationService = quotaAllocationService;
        _identitySync = identitySync ?? new NoOpIdentitySync();
        _invitationIssuer = invitationIssuer ?? new NoOpInvitationIssuer();
        _coordinator = coordinator;
    }

    public async Task<Result<UserDto>> Handle(
        CreateTenantAdminCommand request,
        CancellationToken cancellationToken)
    {
        var normalizedEmail = request.Email.Trim().ToLowerInvariant();

        // 1. Check duplicate email (Chỉ chặn nếu tài khoản đang Active. Nếu đã bị vô hiệu hóa thì cho phép tái sử dụng danh tính)
        var existingUser = await _context.Users
            .IgnoreQueryFilters()
            .Include(u => u.UserRoles)
            .FirstOrDefaultAsync(u => u.Email.ToLower() == normalizedEmail, cancellationToken);

        if (existingUser != null && existingUser.IsActive)
        {
            return Result<UserDto>.Failure($"A user with email '{request.Email}' already exists.");
        }

        // 2. Handle Tenant Provisioning or Validation
        Tenant? tenant = null;

        if (!string.IsNullOrWhiteSpace(request.TenantName))
        {
            // 1. Sinh mã Tenant Code tự động từ tên
            var cleanLetters = new string(request.TenantName.Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
            var codeCandidate = string.IsNullOrWhiteSpace(cleanLetters)
                ? "T_" + Guid.NewGuid().ToString("N")[..6].ToUpper()
                : (cleanLetters.Length > 8 ? cleanLetters[..8] : cleanLetters);

            // Kiểm tra trùng lặp mã Tenant Code
            var codeExists = await _context.Tenants.AnyAsync(t => t.Code == codeCandidate, cancellationToken);
            if (codeExists)
            {
                codeCandidate = $"{codeCandidate[..Math.Min(5, codeCandidate.Length)]}_{Guid.NewGuid().ToString("N")[..4].ToUpper()}";
            }

            // 2. Xử lý gán Storage Provider & Quota ngay khi tạo Tenant (nếu SystemAdmin chọn)
            bool hasProvider = request.StorageProviderId.HasValue && request.StorageProviderId.Value != Guid.Empty;

            // Số dung lượng cấp cho tenant 
            long requestedQuota = hasProvider
                ? (request.StorageQuotaBytes ?? ParseStorageBytes(request.Plan))
                : 0L;

            // Tạo Tenant với StorageQuotaBytes = 0; quota sẽ được cấp qua GrantAsync bên dưới.
            tenant = new Tenant(Guid.NewGuid(), request.TenantName.Trim(), codeCandidate, 0L)
            {
                Description = !string.IsNullOrWhiteSpace(request.Description)
                    ? request.Description.Trim()
                    : (!string.IsNullOrWhiteSpace(request.Plan)
                        ? $"{request.Plan} Subscription Tenant Organization"
                        : "Tenant Organization")
            };

            await _context.Tenants.AddAsync(tenant, cancellationToken);
            await _context.SaveChangesAsync(cancellationToken);

            if (hasProvider && requestedQuota > 0)
            {
                try
                {
                    await _quotaAllocationService.GrantAsync(
                        QuotaOwnerKind.Tenant,
                        tenant.Id,
                        requestedQuota,
                        request.StorageProviderId!.Value,
                        cancellationToken);
                    await _context.SaveChangesAsync(cancellationToken);
                }
                catch (BusinessRuleException ex)
                {
                    return Result<UserDto>.Failure(ex.Message);
                }
                catch
                {
                    return Result<UserDto>.Failure("Đã xảy ra lỗi, vui lòng thử lại.");
                }
            }
        }
        else if (request.TenantId.HasValue)
        {
            tenant = await _context.Tenants
                .FirstOrDefaultAsync(t => t.Id == request.TenantId.Value, cancellationToken);

            if (tenant == null)
            {
                return Result<UserDto>.Failure($"Tenant with ID '{request.TenantId}' does not exist.");
            }
        }

        // 3. Khởi tạo mới hoặc Tái kích hoạt User (TenantAdmin - không gắn DepartmentId)
        var effectiveTenantId = tenant?.Id ?? request.TenantId;
        User user;

        if (existingUser != null)
        {
            // Tái sử dụng danh tính (Reactivation): Giữ nguyên UserId cũ để đồng bộ 1-1 với Auth Service
            user = existingUser;
            user.FirstName = request.FirstName.Trim();
            user.LastName = request.LastName.Trim();
            user.PhoneNumber = string.IsNullOrWhiteSpace(request.PhoneNumber) ? null : request.PhoneNumber.Trim();
            user.TenantId = effectiveTenantId;
            user.Tenant = tenant;
            user.DepartmentId = null;
            user.Department = null;
            user.IsActive = true;
            user.EmailConfirmed = false;
            user.CreatedByUserId = _currentUserService.UserId;
            user.AuthorizationVersion = checked(user.AuthorizationVersion + 1);
            user.UpdatedAt = DateTime.UtcNow;
        }
        else
        {
            // All accounts go through invitation-first flow (spec §2: no self-registration).
            // IsActive=true so Auth can process acceptance; Ready=false in Auth prevents login until accepted
            // Tạo user mới 
            user = new User
            {
                Id = Guid.NewGuid(),
                Email = request.Email.Trim(),
                FirstName = request.FirstName.Trim(),
                LastName = request.LastName.Trim(),
                PhoneNumber = string.IsNullOrWhiteSpace(request.PhoneNumber) ? null : request.PhoneNumber.Trim(),
                TenantId = effectiveTenantId,
                Tenant = tenant,
                DepartmentId = null, // SystemAdmin chỉ tạo TenantAdmin, không thuộc bất kỳ phòng ban nào
                Department = null,
                IsActive = true,
                EmailConfirmed = false,
                CreatedByUserId = _currentUserService.UserId
            };

            await _context.Users.AddAsync(user, cancellationToken);
        }

        // Tự động gán Role TenantAdmin
        var tenantAdminRole = await _context.Roles
            .FirstOrDefaultAsync(r => r.Name == "TenantAdmin", cancellationToken);

        if (tenantAdminRole != null)
        {
            var hasTenantAdminRole = user.UserRoles.Any(ur => ur.RoleId == tenantAdminRole.Id);
            if (!hasTenantAdminRole)
            {
                var newUserRole = new UserRole(Guid.NewGuid(), user.Id, tenantAdminRole.Id);
                user.UserRoles.Add(newUserRole);
                _context.UserRoles.Add(newUserRole);
            }
        }

        // 5. All accounts go through invitation-first flow — issue invitation token via IInvitationIssuer.
        {
            var tokenString = await _invitationIssuer.IssueAsync(user, "TenantAdminInvitation", TimeSpan.FromHours(48), cancellationToken);
            if (_coordinator != null)
            {
                var initiatedBy = _currentUserService.UserId ?? Guid.Empty;
                var scopeKey = user.TenantId.HasValue ? $"tenant:{user.TenantId}" : "global";
                var hashKey = ComputeHash256($"create-user:{user.Id:N}:{user.AuthorizationVersion}");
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

            // Send Email Invitation
            try
            {
                await _emailService.SendTenantAdminInvitationAsync(
                    toEmail: user.Email,
                    recipientName: user.FullName,
                    tenantName: tenant?.Name ?? "Tổ chức",
                    token: tokenString,
                    cancellationToken: cancellationToken);
            }
            catch
            {
                // Không làm gián đoạn luồng tạo tài khoản nếu SMTP gặp sự cố ngoại tuyến
            }
        }

        // T-34: tạo folder Tenant ({tenant.Code}) trên provider SAU KHI account đã lưu. Service không ném lỗi —
        // lỗi provider chỉ đánh dấu ProvisioningState = Failed, không làm hỏng việc tạo account.
        await _folderProvisioning.ProvisionAsync(user.Id, cancellationToken);

        // Fetch back with eager loaded relations for response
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

    private static long ParseStorageBytes(string? value)
    {
        const long defaultBytes = 10L * 1024 * 1024 * 1024;
        if (string.IsNullOrWhiteSpace(value)) return defaultBytes;

        var match = Regex.Match(value.Trim(), @"^(?<n>\d+(?:[.,]\d+)?)\s*(?<u>TB|GB|MB|KB|B)?$", RegexOptions.IgnoreCase);
        if (!match.Success) return defaultBytes;
        if (!double.TryParse(match.Groups["n"].Value.Replace(',', '.'), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var amount) || amount <= 0) return defaultBytes;

        var multiplier = match.Groups["u"].Value.ToUpperInvariant() switch
        {
            "TB" => 1024L * 1024 * 1024 * 1024,
            "MB" => 1024L * 1024,
            "KB" => 1024L,
            "B" => 1L,
            _ => 1024L * 1024 * 1024,
        };

        var bytes = amount * multiplier;
        return bytes >= long.MaxValue ? defaultBytes : (long)bytes;
    }
}
