using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Application.Features.Quota.DTOs;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Quota.Queries.GetPendingQuotaRequestsForApprover;

/// <summary>
/// Danh sách chờ duyệt theo cơ cấu tổ chức: phạm vi xem được xác định bởi vai trò/phòng ban/tenant của người
/// đang đăng nhập (lấy server-side từ ICurrentUserService) qua <see cref="IQuotaApproverRouting"/>,
/// không dựa vào ApproverId lưu trên request.
/// </summary>
public class GetPendingQuotaRequestsForApproverQueryHandler
    : IRequestHandler<GetPendingQuotaRequestsForApproverQuery, Result<List<PendingQuotaRequestDto>>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly IQuotaFeatureGate _quotaFeatureGate;
    private readonly IQuotaApproverRouting _routing;
    private readonly IQuotaSourceResolver _sourceResolver;
    private readonly IDepartmentAuthority _departmentAuthority;

    public GetPendingQuotaRequestsForApproverQueryHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        IQuotaFeatureGate quotaFeatureGate,
        IQuotaApproverRouting routing,
        IQuotaSourceResolver sourceResolver,
        IDepartmentAuthority departmentAuthority)
    {
        _context = context;
        _currentUserService = currentUserService;
        _quotaFeatureGate = quotaFeatureGate;
        _routing = routing;
        _sourceResolver = sourceResolver;
        _departmentAuthority = departmentAuthority;
    }

    public async Task<Result<List<PendingQuotaRequestDto>>> Handle(
        GetPendingQuotaRequestsForApproverQuery request,
        CancellationToken cancellationToken)
    {
        // 0. T-45: feature flag theo tenant.
        if (!await _quotaFeatureGate.IsEnabledForCurrentUserAsync(cancellationToken))
        {
            return Result<List<PendingQuotaRequestDto>>.Failure(QuotaRequestMessages.FeatureDisabled);
        }

        if (!_currentUserService.UserId.HasValue)
        {
            return Result<List<PendingQuotaRequestDto>>.Failure("Không xác định được người dùng.");
        }

        var viewerId = _currentUserService.UserId.Value;

        var scope = await _routing.GetScopeAsync(viewerId, cancellationToken);
        if (scope == null)
        {
            return Result<List<PendingQuotaRequestDto>>.Success(new List<PendingQuotaRequestDto>());
        }

        var baseQuery = _context.QuotaRequests
            .AsNoTracking()
            .Include(r => r.Requester).ThenInclude(u => u.UserRoles).ThenInclude(ur => ur.Role)
            .Include(r => r.Requester).ThenInclude(u => u.Department)
            .Include(r => r.Approver);

        var entities = await _routing.ApplyActionableFilter(baseQuery, scope)
            .OrderBy(r => r.CreatedAt)
            .ToListAsync(cancellationToken);

        var viewerHasPending = await _context.QuotaRequests.AsNoTracking().AnyAsync(
            r => r.RequesterId == viewerId && r.QuotaType == "Storage" && r.Status == QuotaRequestStatus.Pending,
            cancellationToken);

        // Task 4: for TenantAdmin viewing Employee requests, hide CurrentQuotaBytes unless dept is vacant.
        IReadOnlyList<Guid> interimDeptIds = Array.Empty<Guid>();
        if (scope.Role == QuotaAccountRoles.TenantAdmin)
        {
            interimDeptIds = await _departmentAuthority.GetInterimDepartmentIdsAsync(viewerId, cancellationToken);
        }

        var items = new List<PendingQuotaRequestDto>(entities.Count);
        foreach (var r in entities)
        {
            var requester = r.Requester;
            var requesterRole = QuotaAccountRoles.Resolve(requester);

            long? sourceRemaining = null;
            var resolved = await _sourceResolver.ResolveAsync(requester, cancellationToken, tracking: false);
            if (resolved.IsSuccess)
            {
                sourceRemaining = resolved.Value!.SourceRemainingBytes;
            }

            var ownsSource =
                (scope.Role == QuotaAccountRoles.DepartmentAdmin
                 && requesterRole == QuotaAccountRoles.Employee
                 && requester.DepartmentId == scope.DepartmentId)
                || (scope.Role == QuotaAccountRoles.TenantAdmin
                    && requesterRole == QuotaAccountRoles.DepartmentAdmin
                    && requester.TenantId == scope.TenantId);

            // Task 4: TenantAdmin must not see per-employee CurrentQuotaBytes unless dept is vacant (interim).
            long? currentQuotaBytes = r.CurrentQuotaBytes;
            if (scope.Role == QuotaAccountRoles.TenantAdmin
                && requesterRole == QuotaAccountRoles.Employee
                && !(requester.DepartmentId.HasValue && interimDeptIds.Contains(requester.DepartmentId.Value)))
            {
                currentQuotaBytes = null;
            }

            items.Add(new PendingQuotaRequestDto(
                r.Id, r.RequesterId, requester.FullName, requester.Email, requesterRole,
                requester.DepartmentId, requester.Department?.Name,
                r.ApproverId, r.Approver.FullName, r.QuotaType,
                currentQuotaBytes, r.RequestedAdditionalBytes, r.IsTemporary, r.ExpiresAt,
                r.Reason, r.Status, r.CreatedAt, r.EscalatedForOverdue,
                sourceRemaining, ownsSource, viewerHasPending));
        }

        return Result<List<PendingQuotaRequestDto>>.Success(items);
    }
}
