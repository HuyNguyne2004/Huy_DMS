using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Invitations.Queries.GetPendingInvitations;

public sealed class GetPendingInvitationsQueryHandler : IRequestHandler<GetPendingInvitationsQuery, Result<PaginatedList<PendingInvitationDto>>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly IAuthIdentityClient _authIdentityClient;

    public GetPendingInvitationsQueryHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        IAuthIdentityClient authIdentityClient)
    {
        _context = context;
        _currentUserService = currentUserService;
        _authIdentityClient = authIdentityClient;
    }

    public async Task<Result<PaginatedList<PendingInvitationDto>>> Handle(
        GetPendingInvitationsQuery request,
        CancellationToken cancellationToken)
    {
        // 1. Kiểm tra xác thực & vai trò (EARS-01, EARS-02, EARS-03)
        if (!_currentUserService.IsAuthenticated || !_currentUserService.UserId.HasValue)
        {
            return Result<PaginatedList<PendingInvitationDto>>.Failure("Bạn chưa đăng nhập vào hệ thống.");
        }

        var callerRole = _currentUserService.Role;
        if (callerRole != "SystemAdmin" && callerRole != "TenantAdmin" && callerRole != "DepartmentAdmin")
        {
            return Result<PaginatedList<PendingInvitationDto>>.Failure("Bạn không có quyền quản lý lời mời trong hệ thống.");
        }

        // 2. Base Query: thu hẹp tập ứng viên. Lưu ý EmailConfirmed KHÔNG đủ để kết luận:
        // DMS không bao giờ ghi cột đó (xem IAuthIdentityClient.IsActivatedAsync), nên mọi tài
        // khoản sinh ra từ luồng mời thật đều giữ EmailConfirmed = false vĩnh viễn. Quyết định
        // "đã kích hoạt hay chưa" được hỏi Auth ở bước 5b, sau khi đã phân trang.
        var query = _context.Users
            .AsNoTracking()
            .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
            .Include(u => u.Tenant)
            .Include(u => u.Department)
            .Where(u => !u.EmailConfirmed || !u.IsActive);

        // 3. EARS-19: Áp dụng phạm vi quyền theo vai trò người gọi
        if (callerRole == "SystemAdmin")
        {
            // System Admin chỉ quản lý cấp Tenant -> chỉ thấy lời mời TenantAdmin
            query = query.Where(u => u.UserRoles.Any(r => r.Role.Name == "TenantAdmin"));

            if (request.TenantId.HasValue && request.TenantId.Value != Guid.Empty)
            {
                query = query.Where(u => u.TenantId == request.TenantId.Value);
            }
            if (request.DepartmentId.HasValue && request.DepartmentId.Value != Guid.Empty)
            {
                query = query.Where(u => u.DepartmentId == request.DepartmentId.Value);
            }
        }
        else if (callerRole == "TenantAdmin")
        {
            var callerTenantId = _currentUserService.TenantId ?? Guid.Empty;
            // Ép buộc theo Tenant của caller, loại bỏ SystemAdmin
            query = query.Where(u => u.TenantId == callerTenantId &&
                                     !u.UserRoles.Any(r => r.Role.Name == "SystemAdmin"));

            if (request.DepartmentId.HasValue && request.DepartmentId.Value != Guid.Empty)
            {
                query = query.Where(u => u.DepartmentId == request.DepartmentId.Value);
            }
        }
        else if (callerRole == "DepartmentAdmin")
        {
            var callerTenantId = _currentUserService.TenantId ?? Guid.Empty;
            var callerDeptId = _currentUserService.DepartmentId ?? Guid.Empty;
            // Ép buộc theo TenantId và DepartmentId của caller, chỉ lấy Employee
            query = query.Where(u => u.TenantId == callerTenantId &&
                                     u.DepartmentId == callerDeptId &&
                                     u.UserRoles.Any(r => r.Role.Name == "Employee"));
        }

        // 4. EARS-21: Lọc theo từ khóa tìm kiếm (SearchTerm)
        if (!string.IsNullOrWhiteSpace(request.SearchTerm))
        {
            var term = request.SearchTerm.Trim().ToLower();
            query = query.Where(u =>
                u.Email.ToLower().Contains(term) ||
                u.FirstName.ToLower().Contains(term) ||
                u.LastName.ToLower().Contains(term));
        }

        // 5. Đếm tổng số bản ghi & phân trang
        var totalCount = await query.CountAsync(cancellationToken);
        var pageNumber = request.PageNumber > 0 ? request.PageNumber : 1;
        var pageSize = request.PageSize > 0 ? request.PageSize : 20;

        var users = await query
            .OrderByDescending(u => u.CreatedAt)
            .Skip((pageNumber - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        if (users.Count == 0)
        {
            return Result<PaginatedList<PendingInvitationDto>>.Success(
                new PaginatedList<PendingInvitationDto>(
                    Array.Empty<PendingInvitationDto>(),
                    totalCount,
                    pageNumber,
                    pageSize));
        }

        // 5b. Auth là nguồn sự thật duy nhất cho trạng thái kích hoạt. Không có bước này thì
        // tài khoản đã chấp nhận lời mời vẫn nằm lại danh sách mãi mãi, và admin nhìn thấy
        // cùng một người vừa "đang hoạt động" vừa "đang chờ kích hoạt".
        var activationChecks = await Task.WhenAll(users.Select(async user =>
        {
            try
            {
                var activated = await _authIdentityClient.IsActivatedAsync(user.Id, cancellationToken);
                return (User: user, Activated: activated);
            }
            catch (SecurityUnavailableException)
            {
                // Không hỏi được Auth thì giữ lại dòng đó. Thà hiện thừa một lời mời đã xong
                // còn hơn giấu mất một lời mời đang thực sự chờ — admin sẽ không biết để gửi lại.
                return (User: user, Activated: false);
            }
        }));

        var pendingUsers = activationChecks.Where(x => !x.Activated).Select(x => x.User).ToList();

        // Trừ đi số đã kích hoạt phát hiện trên trang này. Con số tổng vì vậy là xấp xỉ: đếm
        // chính xác đòi hỏi một endpoint hỏi Auth theo lô, chưa có trong IAuthIdentityClient.
        totalCount = Math.Max(0, totalCount - (users.Count - pendingUsers.Count));
        users = pendingUsers;

        var userIds = users.Select(u => u.Id).ToList();

        // 6. Tối ưu hiệu năng: Batch query ví Quota để tránh N+1 (nhóm theo UserId để tránh trùng khóa)
        var quotaList = await _context.UserStorageQuotas
            .AsNoTracking()
            .Where(q => userIds.Contains(q.UserId))
            .ToListAsync(cancellationToken);
        var quotas = quotaList
            .GroupBy(q => q.UserId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.CreatedAt).Select(x => x.QuotaBytes).FirstOrDefault());

        // 7. Tối ưu hiệu năng: Batch query AuditLog resend gần nhất để lấy LastInvitationSentAt
        var auditLogs = await _context.AuditLogs
            .AsNoTracking()
            .Where(a => a.EntityId.HasValue &&
                        userIds.Contains(a.EntityId.Value) &&
                        a.Action == "RESEND_INVITATION")
            .ToListAsync(cancellationToken);
        var latestAuditLogs = auditLogs
            .GroupBy(a => a.EntityId!.Value)
            .ToDictionary(g => g.Key, g => g.Max(x => x.CreatedAt));

        var now = DateTime.UtcNow;

        // 8. EARS-20: Ánh xạ DTO và tính toán trạng thái hết hạn Token
        var dtos = users.Select(u =>
        {
            var roleName = u.UserRoles.Select(ur => ur.Role.Name).FirstOrDefault() ?? "Employee";
            latestAuditLogs.TryGetValue(u.Id, out var lastSent);
            DateTime? lastInvitationSentAt = lastSent != default ? lastSent : null;

            var baseDate = lastInvitationSentAt ?? u.CreatedAt;
            var tokenExpiresAt = baseDate.AddHours(48);
            var isExpired = now > tokenExpiresAt;

            quotas.TryGetValue(u.Id, out var quotaBytes);

            return new PendingInvitationDto(
                UserId: u.Id,
                FullName: u.FullName,
                Email: u.Email,
                RoleName: roleName,
                TenantId: u.TenantId,
                TenantName: u.Tenant?.Name,
                DepartmentId: u.DepartmentId,
                DepartmentName: u.Department?.Name,
                QuotaBytes: quotaBytes,
                CreatedAt: u.CreatedAt,
                LastInvitationSentAt: lastInvitationSentAt,
                TokenExpiresAt: tokenExpiresAt,
                IsExpired: isExpired
            );
        }).ToList();

        return Result<PaginatedList<PendingInvitationDto>>.Success(
            new PaginatedList<PendingInvitationDto>(dtos, totalCount, pageNumber, pageSize));
    }
}
