namespace CleanArchCqrs.Application.Features.Quota;

/// <summary>
/// Thông báo lỗi dùng chung cho luồng duyệt/từ chối yêu cầu tăng quota.
/// </summary>
public static class QuotaRequestMessages
{
    public const string AlreadyDecided = "Yêu cầu đã được xử lý trước đó.";

    public const string ConcurrencyConflict =
        "Yêu cầu đã được xử lý hoặc huỷ bởi hành động khác, vui lòng tải lại.";

    // T-45: dùng chung cho mọi handler bị chặn bởi Tenant.QuotaRequestFeatureEnabled == false.
    public const string FeatureDisabled =
        "Tính năng yêu cầu tăng quota chưa được bật cho tổ chức của bạn.";
}
