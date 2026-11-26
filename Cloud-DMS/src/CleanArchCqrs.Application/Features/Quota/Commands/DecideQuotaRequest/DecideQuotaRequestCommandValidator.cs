using FluentValidation;

namespace CleanArchCqrs.Application.Features.Quota.Commands.DecideQuotaRequest;

/// <summary>
/// Chặn duyệt bằng 0 hoặc số âm — trường hợp không cấp gì phải đi qua API từ chối (T-21).
/// Các kiểm tra cần DB (không vượt mức yêu cầu, không vượt quota còn lại) nằm trong handler.
/// </summary>
public class DecideQuotaRequestCommandValidator : AbstractValidator<DecideQuotaRequestCommand>
{
    public DecideQuotaRequestCommandValidator()
    {
        RuleFor(v => v.RequestId)
            .NotEmpty().WithMessage("Mã yêu cầu (RequestId) không hợp lệ.");

        RuleFor(v => v.ApprovedAdditionalBytes)
            .GreaterThan(0)
            .WithMessage("Dung lượng duyệt phải lớn hơn 0. Nếu không cấp thêm, hãy dùng chức năng từ chối.");
    }
}
