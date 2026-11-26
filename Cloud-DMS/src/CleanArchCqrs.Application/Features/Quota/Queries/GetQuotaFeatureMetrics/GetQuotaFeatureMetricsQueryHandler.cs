using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace CleanArchCqrs.Application.Features.Quota.Queries.GetQuotaFeatureMetrics;

/// <summary>
/// T-47: chỉ SystemAdmin gọi được (chặn ở Controller). KHÔNG áp dụng IQuotaFeatureGate ở đây — đây là
/// công cụ theo dõi của SystemAdmin, không phải một hành động "theo tenant" của feature.
/// </summary>
public class GetQuotaFeatureMetricsQueryHandler
    : IRequestHandler<GetQuotaFeatureMetricsQuery, Result<QuotaFeatureMetricsDto>>
{
    private readonly IApplicationDbContext _context;

    public GetQuotaFeatureMetricsQueryHandler(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<Result<QuotaFeatureMetricsDto>> Handle(
        GetQuotaFeatureMetricsQuery request,
        CancellationToken cancellationToken)
    {
        var query = _context.QuotaRequests.AsNoTracking().AsQueryable();

        if (request.FromDate.HasValue)
        {
            query = query.Where(r => r.CreatedAt >= request.FromDate.Value);
        }

        if (request.ToDate.HasValue)
        {
            query = query.Where(r => r.CreatedAt <= request.ToDate.Value);
        }

        // 1. Đếm theo trạng thái.
        var statusCounts = await query
            .GroupBy(r => r.Status)
            .Select(g => new { g.Key, Count = g.Count() })
            .ToListAsync(cancellationToken);

        int CountOf(QuotaRequestStatus status) =>
            statusCounts.FirstOrDefault(s => s.Key == status)?.Count ?? 0;

        // 2. Thời gian xử lý trung bình (CreatedAt -> DecidedAt), chỉ request đã có DecidedAt.
        var decidedTicks = await query
            .Where(r => r.DecidedAt.HasValue)
            .Select(r => (r.DecidedAt!.Value - r.CreatedAt).Ticks)
            .ToListAsync(cancellationToken);

        double? averageProcessingTimeHours = decidedTicks.Count > 0
            ? TimeSpan.FromTicks((long)decidedTicks.Average()).TotalHours
            : null;

        // 3. Số account đang lỗi tạo folder (hiện tại, không lọc theo thời gian).
        var failedProvisioningCount = await _context.Users
            .CountAsync(u => u.ProvisioningState == UserProvisioningState.Failed, cancellationToken);

        var dto = new QuotaFeatureMetricsDto(
            request.FromDate,
            request.ToDate,
            CountOf(QuotaRequestStatus.Pending),
            CountOf(QuotaRequestStatus.Approved),
            CountOf(QuotaRequestStatus.PartiallyApproved),
            CountOf(QuotaRequestStatus.Rejected),
            CountOf(QuotaRequestStatus.Cancelled),
            averageProcessingTimeHours,
            failedProvisioningCount);

        return Result<QuotaFeatureMetricsDto>.Success(dto);
    }
}
