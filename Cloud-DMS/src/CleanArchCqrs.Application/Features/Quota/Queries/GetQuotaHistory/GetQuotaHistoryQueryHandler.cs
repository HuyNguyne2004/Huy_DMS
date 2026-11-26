using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Application.Features.Quota.DTOs;
using CleanArchCqrs.Application.Features.Quota.Services;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Quota.Queries.GetQuotaHistory;

/// <summary>
/// Xử lý truy vấn lịch sử quota (T-32, US-07, BR-11).
/// BẢO MẬT & PHÂN QUYỀN CHỐNG IDOR/BOLA: phạm vi xem được xác định HOÀN TOÀN từ
/// <see cref="ICurrentUserService"/> (vai trò + TenantId/DepartmentId của chính người gọi), KHÔNG tin
/// <see cref="GetQuotaHistoryQuery.AccountId"/> do client gửi để mở rộng phạm vi — tham số này chỉ có
/// tác dụng lọc thêm TRONG phạm vi đã cho phép; nếu nằm ngoài phạm vi, kết quả trả về rỗng.
/// </summary>
public class GetQuotaHistoryQueryHandler : IRequestHandler<GetQuotaHistoryQuery, Result<PagedResult<QuotaHistoryDto>>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly IQuotaFeatureGate _quotaFeatureGate;
    private readonly IDepartmentAuthority _departmentAuthority;

    public GetQuotaHistoryQueryHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        IQuotaFeatureGate quotaFeatureGate,
        IDepartmentAuthority departmentAuthority)
    {
        _context = context;
        _currentUserService = currentUserService;
        _quotaFeatureGate = quotaFeatureGate;
        _departmentAuthority = departmentAuthority;
    }

    public async Task<Result<PagedResult<QuotaHistoryDto>>> Handle(
        GetQuotaHistoryQuery request,
        CancellationToken cancellationToken)
    {
        // 0. T-45: feature flag theo tenant.
        if (!await _quotaFeatureGate.IsEnabledForCurrentUserAsync(cancellationToken))
        {
            return Result<PagedResult<QuotaHistoryDto>>.Failure(QuotaRequestMessages.FeatureDisabled);
        }

        if (!_currentUserService.UserId.HasValue)
        {
            return Result<PagedResult<QuotaHistoryDto>>.Failure("Không xác định được người dùng.");
        }

        var currentUserId = _currentUserService.UserId.Value;
        var callerRole = _currentUserService.Role;

        var page = request.Page < 1 ? 1 : request.Page;
        var pageSize = Math.Clamp(request.PageSize, 1, 100);

        var query = _context.QuotaHistories
            .AsNoTracking()
            .Include(h => h.Account).ThenInclude(u => u.UserRoles).ThenInclude(ur => ur.Role)
            .Include(h => h.QuotaRequest)
                .ThenInclude(r => r!.Requester)
            .Include(h => h.QuotaRequest)
                .ThenInclude(r => r!.Approver)
            .AsSplitQuery()
            .AsQueryable();

        // =========================================================================
        // PHÂN QUYỀN SERVER-SIDE (US-07): xác định phạm vi AccountId được xem theo vai trò hiện tại.
        // =========================================================================
        if (callerRole == "SystemAdmin")
        {
            // Xem được lịch sử của mọi account — không giới hạn thêm.
        }
        else if (callerRole == "TenantAdmin")
        {
            var tenantId = _currentUserService.TenantId;
            if (!tenantId.HasValue || tenantId.Value == Guid.Empty)
            {
                tenantId = await _context.Users
                    .Where(u => u.Id == currentUserId)
                    .Select(u => u.TenantId)
                    .FirstOrDefaultAsync(cancellationToken);
            }

            // Task 4: hide per-employee rows unless TenantAdmin is interim manager of that dept.
            var interimDeptIds = await _departmentAuthority.GetInterimDepartmentIdsAsync(currentUserId, cancellationToken);

            query = query.Where(h =>
                h.AccountId == currentUserId
                || (tenantId.HasValue && h.Account.TenantId == tenantId.Value
                    && (
                        // High-privilege accounts (DepartmentAdmin / TenantAdmin) are always visible.
                        h.Account.UserRoles.Any(ur => ur.Role.Name == QuotaAccountRoles.DepartmentAdmin
                                                   || ur.Role.Name == QuotaAccountRoles.TenantAdmin)
                        // Employee rows: only when their department is currently vacant (interim).
                        || (h.Account.DepartmentId.HasValue && interimDeptIds.Contains(h.Account.DepartmentId.Value))
                    )));
        }
        else if (callerRole == "DepartmentAdmin")
        {
            var departmentId = _currentUserService.DepartmentId;
            if (!departmentId.HasValue || departmentId.Value == Guid.Empty)
            {
                departmentId = await _context.Users
                    .Where(u => u.Id == currentUserId)
                    .Select(u => u.DepartmentId)
                    .FirstOrDefaultAsync(cancellationToken);
            }

            query = query.Where(h => h.AccountId == currentUserId
                || (departmentId.HasValue && h.Account.DepartmentId == departmentId.Value));
        }
        else
        {
            // Employee (hoặc vai trò không xác định): chỉ xem được lịch sử của chính mình.
            query = query.Where(h => h.AccountId == currentUserId);
        }

        // =========================================================================
        // CÁC FILTER THÊM — áp dụng SAU khi đã khoanh phạm vi, nên không thể dùng để mở rộng phạm vi.
        // =========================================================================
        if (request.AccountId.HasValue && request.AccountId.Value != Guid.Empty)
        {
            query = query.Where(h => h.AccountId == request.AccountId.Value);
        }

        if (request.QuotaRequestId.HasValue && request.QuotaRequestId.Value != Guid.Empty)
        {
            query = query.Where(h => h.QuotaRequestId == request.QuotaRequestId.Value);
        }

        if (request.FromDate.HasValue)
        {
            query = query.Where(h => h.OccurredAt >= request.FromDate.Value);
        }

        if (request.ToDate.HasValue)
        {
            query = query.Where(h => h.OccurredAt <= request.ToDate.Value);
        }

        var totalCount = await query.CountAsync(cancellationToken);

        // Lấy entity trước (có Include), rồi map sang DTO ở phía client — tránh vấn đề dịch LINQ
        // (null-propagation trên navigation qua QuotaRequest) không ổn định giữa các EF provider.
        var histories = await query
            .OrderByDescending(h => h.OccurredAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        var items = histories.Select(h => new QuotaHistoryDto(
            h.Id,
            h.AccountId,
            h.Account?.FullName,
            h.Account?.Email,
            h.QuotaRequestId,
            h.EventType,
            h.OldQuotaBytes,
            h.NewQuotaBytes,
            h.Note,
            h.OccurredAt,
            h.QuotaRequest?.RequesterId,
            h.QuotaRequest?.Requester?.FullName,
            h.QuotaRequest?.ApproverId,
            h.QuotaRequest?.Approver?.FullName,
            h.QuotaRequest?.QuotaType,
            h.QuotaRequest?.RequestedAdditionalBytes,
            h.QuotaRequest?.ApprovedAdditionalBytes,
            h.QuotaRequest?.IsTemporary,
            h.QuotaRequest?.ExpiresAt,
            h.QuotaRequest?.Status,
            h.QuotaRequest?.Reason,
            h.QuotaRequest?.RejectionReason)).ToList();

        var pagedResult = new PagedResult<QuotaHistoryDto>
        {
            Items = items,
            TotalCount = totalCount,
            PageNumber = page,
            PageSize = pageSize
        };

        return Result<PagedResult<QuotaHistoryDto>>.Success(pagedResult);
    }
}
