namespace CleanArchCqrs.Application.Features.Quota;

/// <summary>
/// Hằng số dùng chung cho feature yêu cầu/duyệt tăng quota (spec v1.0: BR-02, BR-03).
/// </summary>
public static class QuotaRequestConstants
{
    public const long MaxRequestedAdditionalBytes = 500L * 1024 * 1024 * 1024; // BR-02: 500 GB
    public const int MaxTemporaryDurationDays = 90; // BR-03: 90 ngày

    // T-28: tần suất tối đa nhắc lại 1 request Pending quá hạn (giờ).
    public const int ReminderIntervalHours = 24;

    // T-29 (Q-4, M=7): số ngày Pending trước khi leo thang do quá hạn xử lý.
    public const int EscalationDays = 7;

    /// <summary>
    /// Final review M-7: quy ExpiresAt về UTC thật. Kind Local (client gửi kèm offset, model binding chuyển
    /// sang giờ máy chủ) → <see cref="DateTime.ToUniversalTime"/> để đổi đúng GIÁ TRỊ; Kind Unspecified giữ quy
    /// ước sẵn có của hệ thống (giá trị không offset được hiểu là UTC); Kind Utc giữ nguyên.
    /// </summary>
    public static DateTime NormalizeToUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
    };
}
