using FluentValidation;

namespace CleanArchCqrs.Application.Features.Quota.Commands.CreateQuotaRequest;

/// <summary>
/// Validator cho CreateQuotaRequestCommand — áp dụng BR-02, BR-03, BR-04.
/// BR-01 (chặn khi đã có request Pending cùng loại) và BR-08 (xác định approver) kiểm tra trong
/// handler vì cần truy vấn DB.
/// </summary>
public class CreateQuotaRequestCommandValidator : AbstractValidator<CreateQuotaRequestCommand>
{
    // Asia/Saigon (UTC+7, không có DST) — dùng để tính số ngày tạm thời tối đa (BR-03) cho đúng,
    // tránh lệch ngày biên giới nếu so sánh trực tiếp bằng UTC gần nửa đêm.
    private static readonly TimeZoneInfo SaigonTimeZone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Ho_Chi_Minh");

    public CreateQuotaRequestCommandValidator()
    {
        RuleFor(v => v.Reason)
            .NotEmpty().WithMessage("Lý do yêu cầu (Reason) không được để trống."); // BR-04

        RuleFor(v => v.RequestedAdditionalBytes)
            .GreaterThan(0).WithMessage("Dung lượng yêu cầu thêm phải lớn hơn 0.")
            .LessThanOrEqualTo(QuotaRequestConstants.MaxRequestedAdditionalBytes)
            .WithMessage($"Dung lượng yêu cầu thêm không được vượt quá {QuotaRequestConstants.MaxRequestedAdditionalBytes / (1024 * 1024 * 1024)} GB."); // BR-02

        When(v => v.IsTemporary, () =>
        {
            RuleFor(v => v.ExpiresAt)
                .NotNull().WithMessage("Yêu cầu tạm thời (IsTemporary) phải có thời hạn hết hạn (ExpiresAt).");

            RuleFor(v => v.ExpiresAt!.Value)
                .Must(IsInFuture)
                .WithMessage("Thời hạn hết hạn (ExpiresAt) phải ở trong tương lai.")
                .When(v => v.ExpiresAt.HasValue);

            RuleFor(v => v.ExpiresAt!.Value)
                .Must(IsWithinMaxTemporaryDuration)
                .WithMessage($"Thời hạn tạm thời không được vượt quá {QuotaRequestConstants.MaxTemporaryDurationDays} ngày.")
                .When(v => v.ExpiresAt.HasValue);
        }).Otherwise(() =>
        {
            RuleFor(v => v.ExpiresAt)
                .Must(e => e == null)
                .WithMessage("Yêu cầu vĩnh viễn (IsTemporary = false) không được kèm thời hạn hết hạn (ExpiresAt).");
        });
    }

    private static bool IsInFuture(DateTime expiresAt)
    {
        // So sánh "trong tương lai" là so sánh MỐC THỜI GIAN TUYỆT ĐỐI, không phải ngày lịch — cộng
        // cùng một offset múi giờ vào cả 2 phía không đổi kết quả, nên so trực tiếp trên UTC là đủ
        // và không cần convert múi giờ ở đây.
        var expiresAtUtc = QuotaRequestConstants.NormalizeToUtc(expiresAt); // M-7: convert đúng giá trị, không chỉ đổi nhãn Kind
        return expiresAtUtc > DateTime.UtcNow;
    }

    private static bool IsWithinMaxTemporaryDuration(DateTime expiresAt)
    {
        // BR-03 yêu cầu tính theo NGÀY LỊCH (calendar date) tại múi giờ Asia/Saigon, không phải hiệu
        // số giờ tuyệt đối — cộng cùng offset múi giờ vào cả "now" và "expiresAt" rồi lấy TimeSpan sẽ
        // cho kết quả giống hệt tính trên UTC (offset bị triệt tiêu), nên không xử lý đúng các trường
        // hợp biên gần nửa đêm. Ở đây convert sang DateOnly theo giờ Saigon rồi lấy hiệu số NGÀY LỊCH.
        var expiresAtUtc = QuotaRequestConstants.NormalizeToUtc(expiresAt); // M-7: convert đúng giá trị, không chỉ đổi nhãn Kind
        var expiresDateSaigon = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(expiresAtUtc, SaigonTimeZone));
        var todaySaigon = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, SaigonTimeZone));

        return (expiresDateSaigon.DayNumber - todaySaigon.DayNumber) <= QuotaRequestConstants.MaxTemporaryDurationDays;
    }
}
