namespace CleanArchCqrs.Application.Features.Quota.Queries.GetQuotaFeatureMetrics;

/// <summary>
/// T-47: số liệu theo dõi feature tăng quota sau khi bật cho SystemAdmin. KHÔNG đếm lỗi job worker ở đây
/// — số đó đã có qua ILogger (LogWarning/LogError) ở 4 worker đã xây, theo dõi qua hệ thống log/APM của
/// hạ tầng (xem docs/quota-feature/admin-guide.md), không xây bảng đếm riêng trong DB.
/// </summary>
public record QuotaFeatureMetricsDto(
    DateTime? FromDate,
    DateTime? ToDate,
    int PendingCount,
    int ApprovedCount,
    int PartiallyApprovedCount,
    int RejectedCount,
    int CancelledCount,
    double? AverageProcessingTimeHours,
    int FailedProvisioningAccountCount);
