using CleanArchCqrs.Application.Common.Models;
using MediatR;

namespace CleanArchCqrs.Application.Features.Quota.Queries.GetQuotaFeatureMetrics;

/// <summary>
/// T-47: dành cho SystemAdmin theo dõi feature tăng quota sau khi bật. FromDate/ToDate lọc theo
/// QuotaRequest.CreatedAt (null = không giới hạn).
/// </summary>
public record GetQuotaFeatureMetricsQuery(DateTime? FromDate, DateTime? ToDate)
    : IRequest<Result<QuotaFeatureMetricsDto>>;
